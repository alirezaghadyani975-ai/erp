using Erp.Costing.Application.Abstractions;
using Erp.Costing.Contracts;
using Erp.Costing.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Costing.Application.Absorption;

/// <summary>
/// نرخ ساعتی دستمزد مستقیم ماه: برای هر کارمندی که حقوقش (محاسبه‌شده یا قطعی) به مراکز تولیدی تقسیم شده،
/// هزینه سهم تولیدی ÷ ساعت کارکرد حقوقی / حضور فیزیکی / ثبت‌شده در گزارش‌های تولید. نرخ انتخابی ماه را محاسبه بها جذب می‌کند.
/// </summary>
public class LaborRateService(ICostingDbContext db, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    /// <summary>ساعت کار روزانه وقتی پارامتر سال و گروه ندارد (۴۴ ساعت در ۶ روز).</summary>
    public const decimal DefaultDayHours = 7.33m;

    public async Task<List<LaborPeriodDto>> PeriodsAsync(short fiscalYearId, CancellationToken ct)
    {
        access.Demand(CostingPermissions.LaborRateView);
        var periods = await db.FiscalPeriods.Where(p => p.FiscalYearId == fiscalYearId).OrderBy(p => p.StartDate).ToListAsync(ct);
        var ids = periods.Select(p => p.Id).ToList();
        var runs = await db.LaborRateRuns.AsNoTracking().Where(r => ids.Contains(r.FiscalPeriodId)).ToDictionaryAsync(r => r.FiscalPeriodId, ct);
        return periods.Select(p => runs.TryGetValue(p.Id, out var r)
                ? new LaborPeriodDto(p.Id, p.Title, PersianDate.ToPersian(p.StartDate), PersianDate.ToPersian(p.EndDate), true, r.Basis,
                    PersianDate.ToPersianDateTime(r.ComputedAt))
                : new LaborPeriodDto(p.Id, p.Title, PersianDate.ToPersian(p.StartDate), PersianDate.ToPersian(p.EndDate), false, null, null))
            .ToList();
    }

    public async Task<LaborRateSheetDto?> GetAsync(int periodId, CancellationToken ct)
    {
        access.Demand(CostingPermissions.LaborRateView);
        var period = await PeriodAsync(periodId, ct);
        var run = await db.LaborRateRuns.AsNoTracking().Include(r => r.Rates).FirstOrDefaultAsync(r => r.FiscalPeriodId == periodId, ct);
        return run is null ? null : await ToDtoAsync(run, period, [], ct);
    }

    /// <summary>محاسبه (یا محاسبه دوباره) سه نرخ ماه؛ نرخ انتخابی قبلی حفظ می‌شود.</summary>
    public async Task<LaborRateSheetDto> ComputeAsync(int periodId, CancellationToken ct)
    {
        access.Demand(CostingPermissions.LaborRateCompute);
        var period = await PeriodAsync(periodId, ct);
        var (year, month) = YearMonth(period.StartDate);
        var warnings = new List<string>();

        var attendances = await db.PayAttendances.Where(a => a.Year == year && a.Month == month && a.RunStatus >= 2).ToListAsync(ct);
        if (attendances.Count == 0)
            throw new DomainException($"حقوق محاسبه‌شده‌ای برای {period.Title} نیست؛ اول حقوق ماه را محاسبه کنید.");
        if (await db.PayAttendances.AnyAsync(a => a.Year == year && a.Month == month && a.RunStatus == 2, ct))
            warnings.Add("حقوق این ماه هنوز قطعی نشده است؛ بعد از قطعی کردن، نرخ را دوباره محاسبه کنید.");
        if (await db.PayAttendances.AnyAsync(a => a.Year == year && a.Month == month && a.RunStatus == 1, ct))
            warnings.Add("یک حقوق این ماه نیازمند محاسبه است و در نرخ نیامد.");

        var production = await ProductionCenterIdsAsync(ct);
        var attendanceIds = attendances.Select(a => a.Id).ToList();
        var centers = (await db.PayAttendanceCenters.Where(c => attendanceIds.Contains(c.AttendanceId)).ToListAsync(ct))
            .ToLookup(c => c.AttendanceId);
        var runIds = attendances.Select(a => a.RunId).Distinct().ToList();
        var costs = (await db.PayCosts.Where(c => runIds.Contains(c.RunId)).ToListAsync(ct)).ToDictionary(c => (c.RunId, c.EmployeeId), c => c.Cost);
        var dayHours = await DayHoursAsync(year, attendances.Select(a => a.GroupId).OfType<int>().Distinct().ToList(), ct);
        var productionHours = await (from o in db.ProdOperators
                                     join r in db.ProdReports on o.ReportId equals r.Id
                                     where r.ReportDate >= period.StartDate && r.ReportDate <= period.EndDate
                                     group o by o.EmployeeId into g
                                     select new { EmployeeId = g.Key, Hours = g.Sum(x => x.Hours) }).ToDictionaryAsync(x => x.EmployeeId, x => x.Hours, ct);

        var rows = new Dictionary<int, (decimal Share, decimal Cost, decimal Payroll, decimal? Presence)>();
        foreach (var a in attendances)
        {
            var share = centers[a.Id].Where(c => production.Contains(c.CostCenterId)).Sum(c => c.Percent) / 100m;
            if (share == 0) continue;
            var hours = dayHours(a.GroupId);
            var cost = costs.GetValueOrDefault((a.RunId, a.EmployeeId)) * share;
            var payroll = (a.WorkDays * hours + a.OtHours) * share;
            decimal? presence = a.PresenceHours is decimal p ? p * share : null;
            var prev = rows.GetValueOrDefault(a.EmployeeId);
            rows[a.EmployeeId] = (Math.Max(prev.Share, share), prev.Cost + cost, prev.Payroll + payroll,
                presence is null && prev.Presence is null ? null : (prev.Presence ?? 0) + (presence ?? 0));
        }
        var names = await EmployeeNamesAsync(rows.Keys.Concat(productionHours.Keys).Distinct().ToList(), ct);
        foreach (var (employee, hours) in productionHours.Where(h => !rows.ContainsKey(h.Key) && h.Value > 0))
            warnings.Add($"{names.GetValueOrDefault(employee, "?")} در گزارش‌های تولید {hours:0.##} ساعت دارد ولی حقوقش به مرکز تولیدی تقسیم نشده است؛ " +
                         "ساعتش با میانگین نرخ ماه جذب می‌شود.");
        if (rows.Count == 0)
            throw new DomainException("در حقوق این ماه کارکرد هیچ کارمندی به مرکز هزینه تولیدی تقسیم نشده است.");
        foreach (var (employee, r) in rows.Where(r => r.Value.Presence is null))
            warnings.Add($"ساعت حضور {names.GetValueOrDefault(employee, "?")} در کارکرد حقوق وارد نشده است؛ نرخ حضور ندارد.");

        var run = await db.LaborRateRuns.Include(r => r.Rates).FirstOrDefaultAsync(r => r.FiscalPeriodId == periodId, ct);
        if (run is null)
        {
            run = new LaborRateRun(periodId);
            db.Add(run);
        }
        run.Replace(rows.Select(r => new LaborRate(r.Key, r.Value.Share * 100, r.Value.Cost, r.Value.Payroll, r.Value.Presence,
            productionHours.GetValueOrDefault(r.Key))), user.UserId, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(run, period, warnings, ct);
    }

    public async Task SetBasisAsync(int periodId, LaborRateBasis basis, string? notes, CancellationToken ct)
    {
        access.Demand(CostingPermissions.LaborRateCompute);
        var run = await db.LaborRateRuns.FirstOrDefaultAsync(r => r.FiscalPeriodId == periodId, ct)
                  ?? throw new DomainException("نرخ این ماه هنوز محاسبه نشده است.");
        run.SetBasis(basis, notes);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int periodId, CancellationToken ct)
    {
        access.Demand(CostingPermissions.LaborRateCompute);
        var run = await db.LaborRateRuns.Include(r => r.Rates).FirstOrDefaultAsync(r => r.FiscalPeriodId == periodId, ct);
        if (run is null) return;
        db.Remove(run);
        await db.SaveChangesAsync(ct);
    }

    // ---------------- کمکی ----------------

    internal static (short Year, byte Month) YearMonth(DateOnly date)
    {
        var text = PersianDate.ToPersian(date); // 1405/07/01
        return (short.Parse(text[..4]), byte.Parse(text.Substring(5, 2)));
    }

    private async Task<CostPeriodRef> PeriodAsync(int id, CancellationToken ct) =>
        await db.FiscalPeriods.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("دوره مالی پیدا نشد.");

    private async Task<HashSet<int>> ProductionCenterIdsAsync(CancellationToken ct) =>
        (await (from c in db.CostCenters join t in db.CostCenterTypes on c.CenterTypeId equals t.Id
                where t.Function == CostFunction.Production select c.Id).ToListAsync(ct)).ToHashSet();

    /// <summary>ساعت کار روزانه: جایگزین گروه استخدامی، پارامتر سال، یا پیش‌فرض.</summary>
    private async Task<Func<int?, decimal>> DayHoursAsync(short year, List<int> groupIds, CancellationToken ct)
    {
        var values = await db.PayParams.Where(p => p.Code == "DAY_HOURS" && (p.Year == year || (p.GroupId != null && groupIds.Contains(p.GroupId.Value))))
            .ToListAsync(ct);
        var yearValue = values.FirstOrDefault(v => v.Year == year)?.Value;
        var groups = values.Where(v => v.GroupId is not null).ToDictionary(v => v.GroupId!.Value, v => v.Value);
        return g => g is int id && groups.TryGetValue(id, out var h) && h > 0 ? h : yearValue is > 0 ? yearValue.Value : DefaultDayHours;
    }

    private async Task<Dictionary<int, string>> EmployeeNamesAsync(List<int> ids, CancellationToken ct) =>
        await db.Employees.Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => $"{e.PersonnelNo} {e.DisplayName}", ct);

    private async Task<LaborRateSheetDto> ToDtoAsync(LaborRateRun run, CostPeriodRef period, List<string> warnings, CancellationToken ct)
    {
        var ids = run.Rates.Select(r => r.EmployeeId).ToList();
        var employees = await db.Employees.Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        var rows = run.Rates.Select(r =>
            {
                var e = employees.GetValueOrDefault(r.EmployeeId);
                return new LaborRateRowDto(r.EmployeeId, e?.PersonnelNo ?? "", e?.DisplayName ?? "?", r.ProductionShare, r.Cost, r.PayrollHours,
                    r.PresenceHours, r.ProductionHours, r.PayrollRate, r.PresenceRate, r.ProductionRate);
            })
            .OrderBy(r => r.PersonnelNo).ToList();
        return new LaborRateSheetDto(period.Id, period.Title, run.Basis, run.Notes, PersianDate.ToPersianDateTime(run.ComputedAt), rows,
            run.AverageRate(LaborRateBasis.Payroll), run.AverageRate(LaborRateBasis.Presence), run.AverageRate(LaborRateBasis.Production), warnings);
    }
}
