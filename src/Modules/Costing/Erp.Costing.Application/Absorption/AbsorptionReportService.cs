using Erp.Costing.Application.Abstractions;
using Erp.Costing.Contracts;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Costing.Application.Absorption;

/// <summary>
/// جذب کمتر/بیشتر مراکز تولیدی در هر ماه:
/// دستمزد واقعی = هزینه «حقوق و دستمزد» سندشده با تفصیلی مرکز؛ دستمزد جذب‌شده = ساعت اپراتورها × نرخ انتخابی ماه.
/// سربار واقعی = سربار نهایی مرکز در تسهیم واقعی همان ماه (هزینه مستقیم غیرحقوقی + دریافتی از مراکز خدماتی)؛ سربار جذب‌شده = مبنا × نرخ ماه.
/// اختلاف مثبت = جذب کمتر (هزینه‌ای که به محصول نرسید)، منفی = جذب بیشتر.
/// </summary>
public class AbsorptionReportService(ICostingDbContext db, IAccessControl access)
{
    public async Task<ReportTable> RunAsync(string? from, string? to, CancellationToken ct)
    {
        access.Demand(CostingPermissions.AllocationView);
        var start = PersianDate.TryParse(from, out var f) ? f : throw new DomainException("تاریخ شروع معتبر نیست.");
        var end = PersianDate.TryParse(to, out var t) ? t : throw new DomainException("تاریخ پایان معتبر نیست.");
        if (start > end) throw new DomainException("تاریخ شروع بعد از تاریخ پایان است.");
        var periods = await db.FiscalPeriods.Where(p => p.EndDate >= start && p.StartDate <= end).OrderBy(p => p.StartDate).ToListAsync(ct);
        if (periods.Count > 24) throw new DomainException("بازه گزارش حداکثر ۲۴ ماه است.");

        var production = (await (from c in db.CostCenters join ty in db.CostCenterTypes on c.CenterTypeId equals ty.Id
                                 where ty.Function == CostFunction.Production select new { c.Id, c.Title }).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => c.Title);
        var cells = new Dictionary<(int Center, int Period), (decimal ActLabor, decimal AbsLabor, decimal ActOverhead, decimal AbsOverhead)>();
        var notes = new List<string>();
        void Add(int center, int period, decimal actLabor = 0, decimal absLabor = 0, decimal actOverhead = 0, decimal absOverhead = 0)
        {
            var c = cells.GetValueOrDefault((center, period));
            cells[(center, period)] = (c.ActLabor + actLabor, c.AbsLabor + absLabor, c.ActOverhead + actOverhead, c.AbsOverhead + absOverhead);
        }

        foreach (var p in periods)
        {
            var payroll = await db.CenterCosts.Where(x => x.IsPayroll && x.VoucherDate >= p.StartDate && x.VoucherDate <= p.EndDate)
                .GroupBy(x => x.CenterId).Select(g => new { g.Key, Amount = g.Sum(x => x.Amount) }).ToListAsync(ct);
            foreach (var x in payroll.Where(x => production.ContainsKey(x.Key))) Add(x.Key, p.Id, actLabor: x.Amount);

            var (rows, _, _) = await AllocationService.BuildAsync(db, p.StartDate, p.EndDate, ct);
            foreach (var r in rows.Where(r => r.Function == CostFunction.Production)) Add(r.CenterId, p.Id, actOverhead: r.Remaining);

            var reportIds = await db.ProdReports.Where(r => r.ReportDate >= p.StartDate && r.ReportDate <= p.EndDate).Select(r => r.Id).ToListAsync(ct);
            if (reportIds.Count == 0) continue;
            var (_, parts, warnings) = await ProductionAbsorption.DetailAsync(db, p.Id, reportIds, ct);
            notes.AddRange(warnings);
            foreach (var part in parts.Where(x => production.ContainsKey(x.CenterId)))
                Add(part.CenterId, p.Id, absLabor: part.Labor, absOverhead: part.Overhead);
        }

        static decimal R(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
        ReportRow Row(string title, IEnumerable<(decimal ActLabor, decimal AbsLabor, decimal ActOverhead, decimal AbsOverhead)> values, List<ReportRow>? children)
        {
            var v = values.ToList();
            var (al, bl, ao, bo) = (R(v.Sum(x => x.ActLabor)), R(v.Sum(x => x.AbsLabor)), R(v.Sum(x => x.ActOverhead)), R(v.Sum(x => x.AbsOverhead)));
            return new ReportRow(new Dictionary<string, object?>
            {
                ["title"] = title, ["actLabor"] = al, ["absLabor"] = bl, ["diffLabor"] = al - bl,
                ["actOverhead"] = ao, ["absOverhead"] = bo, ["diffOverhead"] = ao - bo, ["diff"] = al - bl + ao - bo
            }, children);
        }

        var periodTitles = periods.ToDictionary(p => p.Id, p => p.Title);
        var order = periods.Select((p, i) => (p.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var result = cells.GroupBy(c => c.Key.Center).OrderBy(g => production[g.Key])
            .Select(g => Row(production[g.Key], g.Select(x => x.Value),
                g.OrderBy(x => order[x.Key.Period]).Select(x => Row(periodTitles[x.Key.Period], [x.Value], null)).ToList()))
            .ToList();

        var subtitle = new List<string> { $"از {PersianDate.ToPersian(start)} تا {PersianDate.ToPersian(end)}", "اختلاف مثبت = جذب کمتر، منفی = جذب بیشتر" };
        subtitle.AddRange(notes.Distinct());
        return new ReportTable("جذب کمتر/بیشتر دستمزد و سربار مراکز تولید", subtitle,
        [
            new("title", "مرکز / ماه"),
            new("actLabor", "واقعی", ReportColumnKind.Amount, "دستمزد مستقیم"), new("absLabor", "جذب‌شده", ReportColumnKind.Amount, "دستمزد مستقیم"),
            new("diffLabor", "کمتر/بیشتر", ReportColumnKind.Amount, "دستمزد مستقیم"),
            new("actOverhead", "واقعی", ReportColumnKind.Amount, "سربار"), new("absOverhead", "جذب‌شده", ReportColumnKind.Amount, "سربار"),
            new("diffOverhead", "کمتر/بیشتر", ReportColumnKind.Amount, "سربار"),
            new("diff", "جمع کمتر/بیشتر", ReportColumnKind.Amount)
        ], result, true, "به تفکیک ماه");
    }
}
