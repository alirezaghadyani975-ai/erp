using Erp.Costing.Application.Abstractions;
using Erp.Costing.Contracts;
using Erp.SharedKernel.Calendar;
using Microsoft.EntityFrameworkCore;

namespace Erp.Costing.Application.Absorption;

/// <summary>
/// جذب گزارش‌های تولید یک ماه با نرخ‌های ذخیره‌شده (سرویس داخلی بین ماژول‌ها؛ مجوز نمی‌خواهد):
/// دستمزد = Σ ساعت اپراتور × نرخ انتخابی او (بی‌نرخ: میانگین ماه؛ بدون اپراتور: نفر-ساعت واقعی مراکز × میانگین)؛
/// سربار = Σ مقدار مبنای جذب هر مرکز در گزارش × نرخ سربار ماه همان مرکز.
/// </summary>
public class ProductionAbsorption(ICostingDbContext db) : IProductionAbsorption
{
    public async Task<AbsorptionResult> ForPeriodAsync(int fiscalPeriodId, IReadOnlyCollection<long> reportIds, CancellationToken ct)
    {
        var warnings = new List<string>();
        if (reportIds.Count == 0) return new AbsorptionResult(new Dictionary<long, ReportAbsorption>(), warnings);
        var ids = reportIds.Distinct().ToList();
        var period = await db.FiscalPeriods.FirstAsync(p => p.Id == fiscalPeriodId, ct);

        var reports = await db.ProdReports.Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        var operations = (await db.ProdOperations.Where(o => ids.Contains(o.ReportId)).ToListAsync(ct)).ToLookup(o => o.ReportId);
        var operators = (await db.ProdOperators.Where(o => ids.Contains(o.ReportId)).ToListAsync(ct)).ToLookup(o => o.ReportId);
        var scraps = (await db.ProdScraps.Where(s => ids.Contains(s.ReportId)).ToListAsync(ct)).ToLookup(s => s.ReportId);

        var labor = await db.LaborRateRuns.AsNoTracking().Include(r => r.Rates).FirstOrDefaultAsync(r => r.FiscalPeriodId == fiscalPeriodId, ct);
        var basis = labor?.Basis ?? LaborRateBasis.Production;
        var rates = labor?.Rates.Where(r => r.Rate(basis) is not null).ToDictionary(r => r.EmployeeId, r => r.Rate(basis)!.Value) ?? [];
        var average = labor?.AverageRate(basis);
        var overhead = await db.OverheadRates.AsNoTracking().Where(r => r.FiscalPeriodId == fiscalPeriodId).ToDictionaryAsync(r => r.CenterId, ct);
        var production = (await (from c in db.CostCenters join t in db.CostCenterTypes on c.CenterTypeId equals t.Id
                                 where t.Function == CostFunction.Production select new { c.Id, c.Title }).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => c.Title);

        if (labor is null)
            warnings.Add($"نرخ ساعتی دستمزد {period.Title} محاسبه نشده است؛ دستمزد گزارش‌های تولید صفر جذب شد (صفحه «نرخ ساعتی دستمزد»).");
        if (overhead.Count == 0)
            warnings.Add($"نرخ سربار {period.Title} ثبت نشده است؛ سربار گزارش‌های تولید صفر جذب شد (صفحه «جدول تسهیم»).");

        var missingCenters = new HashSet<int>();
        var noRate = new HashSet<int>();
        var result = new Dictionary<long, ReportAbsorption>();
        foreach (var r in reports)
        {
            var label = $"گزارش تولید {r.DocNo} ({PersianDate.ToPersian(r.ReportDate)})";
            decimal laborAmount = 0;
            if (labor is not null)
            {
                var ops = operators[r.Id].Where(o => o.Hours > 0).ToList();
                if (ops.Count > 0)
                    foreach (var o in ops)
                    {
                        if (rates.TryGetValue(o.EmployeeId, out var rate)) laborAmount += o.Hours * rate;
                        else if (average is decimal avg)
                        {
                            laborAmount += o.Hours * avg;
                            noRate.Add(o.EmployeeId);
                        }
                    }
                else
                {
                    var manHours = operations[r.Id].Sum(o => o.ActualManSeconds) / 3600m;
                    if (manHours > 0 && average is decimal avg) laborAmount = manHours * avg;
                    if (manHours > 0) warnings.Add($"{label} اپراتور ندارد؛ نفر-ساعت واقعی مراکز با میانگین نرخ ماه جذب شد.");
                }
            }

            decimal overheadAmount = 0;
            foreach (var o in operations[r.Id])
            {
                if (overhead.TryGetValue(o.CostCenterId, out var rate))
                    overheadAmount += rate.Rate * rate.Basis switch
                    {
                        AbsorptionBasis.ManHours => o.ActualManSeconds / 3600m,
                        AbsorptionBasis.MachineHours => o.ActualMachineSeconds / 3600m,
                        _ => r.Quantity
                    };
                else if (overhead.Count > 0 && production.ContainsKey(o.CostCenterId)) missingCenters.Add(o.CostCenterId);
            }

            result[r.Id] = new ReportAbsorption(r.Id, r.ProductId, r.Quantity, Rial(laborAmount), Rial(overheadAmount),
                scraps[r.Id].Where(s => s.ActualQty > 0).Select(s => new AbsorbedScrap(s.ItemId, s.ActualQty, s.ScrapType == 2)).ToList());
        }

        if (noRate.Count > 0)
        {
            var names = await db.Employees.Where(e => noRate.Contains(e.Id)).Select(e => e.PersonnelNo + " " + e.DisplayName).ToListAsync(ct);
            warnings.Add($"این اپراتورها نرخ دستمزد ماه ندارند و با میانگین نرخ جذب شدند: {string.Join("، ", names)}.");
        }
        foreach (var c in missingCenters)
            warnings.Add($"مرکز تولیدی «{production[c]}» نرخ سربار {period.Title} ندارد؛ سربارش جذب نشد.");
        return new AbsorptionResult(result, warnings);
    }

    private static decimal Rial(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}
