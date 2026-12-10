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
        if (reportIds.Count == 0) return new AbsorptionResult(new Dictionary<long, ReportAbsorption>(), []);
        var (reports, parts, warnings) = await DetailAsync(db, fiscalPeriodId, reportIds, ct);
        var scraps = (await db.ProdScraps.Where(s => reportIds.Contains(s.ReportId)).ToListAsync(ct)).ToLookup(s => s.ReportId);
        var byReport = parts.ToLookup(p => p.ReportId);
        var result = reports.ToDictionary(r => r.Id, r => new ReportAbsorption(r.Id, r.ProductId, r.Quantity,
            Rial(byReport[r.Id].Sum(p => p.Labor)), Rial(byReport[r.Id].Sum(p => p.Overhead)),
            scraps[r.Id].Where(s => s.ActualQty > 0).Select(s => new AbsorbedScrap(s.ItemId, s.ActualQty, s.ScrapType == 2)).ToList()));
        return new AbsorptionResult(result, warnings);
    }

    /// <summary>سهم دستمزد و سربار جذب‌شده هر گزارش به تفکیک مرکز (دستمزد اپراتور به مرکز اپراتور یا اولین مرکز گزارش).</summary>
    internal sealed record Part(long ReportId, int CenterId, decimal Labor, decimal Overhead);

    internal static async Task<(List<ProdReportRef> Reports, List<Part> Parts, List<string> Warnings)> DetailAsync(
        ICostingDbContext db, int fiscalPeriodId, IReadOnlyCollection<long> reportIds, CancellationToken ct)
    {
        var warnings = new List<string>();
        var ids = reportIds.Distinct().ToList();
        var period = await db.FiscalPeriods.FirstAsync(p => p.Id == fiscalPeriodId, ct);

        var reports = await db.ProdReports.Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        var operations = (await db.ProdOperations.Where(o => ids.Contains(o.ReportId)).ToListAsync(ct)).ToLookup(o => o.ReportId);
        var operators = (await db.ProdOperators.Where(o => ids.Contains(o.ReportId)).ToListAsync(ct)).ToLookup(o => o.ReportId);

        var labor = await db.LaborRateRuns.AsNoTracking().Include(r => r.Rates).FirstOrDefaultAsync(r => r.FiscalPeriodId == fiscalPeriodId, ct);
        var basis = labor?.Basis ?? LaborRateBasis.Production;
        var rates = labor?.Rates.Where(r => r.Rate(basis) is not null).ToDictionary(r => r.EmployeeId, r => r.Rate(basis)!.Value) ?? [];
        var average = labor?.AverageRate(basis);
        var overhead = await db.OverheadRates.AsNoTracking().Where(r => r.FiscalPeriodId == fiscalPeriodId).ToDictionaryAsync(r => r.CenterId, ct);
        var production = (await (from c in db.CostCenters join t in db.CostCenterTypes on c.CenterTypeId equals t.Id
                                 where t.Function == CostFunction.Production select new { c.Id, c.Title }).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => c.Title);

        if (labor is null && reports.Count > 0)
            warnings.Add($"نرخ ساعتی دستمزد {period.Title} محاسبه نشده است؛ دستمزد گزارش‌های تولید صفر جذب شد (صفحه «نرخ ساعتی دستمزد»).");
        if (overhead.Count == 0 && reports.Count > 0)
            warnings.Add($"نرخ سربار {period.Title} ثبت نشده است؛ سربار گزارش‌های تولید صفر جذب شد (صفحه «جدول تسهیم»).");

        var missingCenters = new HashSet<int>();
        var noRate = new HashSet<int>();
        var parts = new List<Part>();
        foreach (var r in reports)
        {
            var label = $"گزارش تولید {r.DocNo} ({PersianDate.ToPersian(r.ReportDate)})";
            var firstCenter = operations[r.Id].Select(o => o.CostCenterId).FirstOrDefault();
            if (labor is not null)
            {
                var ops = operators[r.Id].Where(o => o.Hours > 0).ToList();
                if (ops.Count > 0)
                    foreach (var o in ops)
                    {
                        decimal? rate = rates.TryGetValue(o.EmployeeId, out var own) ? own : average;
                        if (rate is null) continue;
                        if (!rates.ContainsKey(o.EmployeeId)) noRate.Add(o.EmployeeId);
                        parts.Add(new Part(r.Id, o.CostCenterId ?? firstCenter, o.Hours * rate.Value, 0));
                    }
                else
                {
                    foreach (var o in operations[r.Id].Where(o => o.ActualManSeconds > 0))
                        if (average is decimal avg) parts.Add(new Part(r.Id, o.CostCenterId, o.ActualManSeconds / 3600m * avg, 0));
                    if (operations[r.Id].Any(o => o.ActualManSeconds > 0))
                        warnings.Add($"{label} اپراتور ندارد؛ نفر-ساعت واقعی مراکز با میانگین نرخ ماه جذب شد.");
                }
            }

            foreach (var o in operations[r.Id])
            {
                if (overhead.TryGetValue(o.CostCenterId, out var rate))
                    parts.Add(new Part(r.Id, o.CostCenterId, 0, rate.Rate * rate.Basis switch
                    {
                        AbsorptionBasis.ManHours => o.ActualManSeconds / 3600m,
                        AbsorptionBasis.MachineHours => o.ActualMachineSeconds / 3600m,
                        _ => r.Quantity
                    }));
                else if (overhead.Count > 0 && production.ContainsKey(o.CostCenterId)) missingCenters.Add(o.CostCenterId);
            }
        }

        if (noRate.Count > 0)
        {
            var names = await db.Employees.Where(e => noRate.Contains(e.Id)).Select(e => e.PersonnelNo + " " + e.DisplayName).ToListAsync(ct);
            warnings.Add($"این اپراتورها نرخ دستمزد ماه ندارند و با میانگین نرخ جذب شدند: {string.Join("، ", names)}.");
        }
        foreach (var c in missingCenters)
            warnings.Add($"مرکز تولیدی «{production[c]}» نرخ سربار {period.Title} ندارد؛ سربارش جذب نشد.");
        return (reports, parts, warnings);
    }

    private static decimal Rial(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}
