using Erp.Accounting.Contracts;
using Erp.Assets.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Assets.Application;

/// <summary>یک دارایی با رویدادها و استهلاک محاسبه‌شده‌اش؛ ورودی محاسبه و گزارش‌ها.</summary>
/// <param name="Lines">استهلاک هر ماه (ماه پایان محاسبه، مبلغ).</param>
internal sealed record AssetState(Asset Asset, List<AssetDoc> Docs, List<(int Month, DateOnly End, decimal Amount)> Lines, DepreciationCalculator Calculator)
{
    public decimal Accumulated => Asset.OpeningAccumulated + Lines.Sum(l => l.Amount);
    public int? LastMonth => Lines.Count == 0 ? null : Lines.Max(l => l.Month);
    public AssetDoc? OutDoc => Docs.FirstOrDefault(d => d.IsOut);

    /// <summary>اولین ماهی که هنوز محاسبه نشده است.</summary>
    public int NextMonth => Math.Max(LastMonth + 1 ?? int.MinValue, Calculator.FirstMonth);

    /// <summary>استهلاک محاسبه‌نشده تا پایان ماه (ماه خروج و بعدش حساب نمی‌شود).</summary>
    public (decimal Amount, int Months) Compute(int toMonth)
    {
        var from = NextMonth;
        var to = OutDoc is { } o ? Math.Min(toMonth, PersianMonth.Of(o.DocDate) - 1) : toMonth;
        if (from > to) return (0, 0);
        var yearStart = Calculator.YearStart(from);
        return Calculator.Compute(from, to, Accumulated, Asset.OpeningAccumulated + Lines.Where(l => l.Month < yearStart).Sum(l => l.Amount));
    }

    /// <summary>مرکز هزینه دارایی در پایان روز.</summary>
    public int? CenterAt(DateOnly date) =>
        (Docs.Where(d => d.Kind is AssetDocKind.Acquire or AssetDocKind.Move && d.DocDate <= date).OrderBy(d => d.DocDate).ThenBy(d => d.Id).LastOrDefault() ?? Docs[0]).CenterId;

    public decimal CostAt(DateOnly date) => Docs.Where(d => d.Kind is AssetDocKind.Acquire or AssetDocKind.Improve && d.DocDate <= date).Sum(d => d.Amount);

    /// <summary>استهلاک انباشته در پایان روز؛ مانده اول دوره از روز پیش از تاریخ اول دوره.</summary>
    public decimal AccumulatedAt(DateOnly date) =>
        (Asset.OpeningDate is { } o && o.AddDays(-1) <= date ? Asset.OpeningAccumulated : 0) + Lines.Where(l => l.End <= date).Sum(l => l.Amount);
}

internal static class AssetBook
{
    public static decimal Cost(IEnumerable<AssetDoc> docs) => docs.Where(d => d.Kind is AssetDocKind.Acquire or AssetDocKind.Improve).Sum(d => d.Amount);

    /// <summary>ماهی که مخارج از آن در استهلاک می‌آید: ماه بعد، یا همان ماه اگر روز اولش باشد.</summary>
    public static int EffectiveMonth(DateOnly date) => PersianMonth.Of(date) + (PersianMonth.Day(date) == 1 ? 0 : 1);

    public static string MonthTitle(int month) => PersianDate.ToPersian(PersianMonth.FirstDay(month))[..7];

    public static async Task<List<AssetState>> LoadAsync(IAssetsDbContext db, IReadOnlyCollection<int>? ids, CancellationToken ct)
    {
        var assets = await db.Assets.AsNoTracking().Where(a => ids == null || ids.Contains(a.Id)).OrderBy(a => a.Code).ToListAsync(ct);
        var docs = (await db.Docs.AsNoTracking().Where(d => ids == null || ids.Contains(d.AssetId)).OrderBy(d => d.DocDate).ThenBy(d => d.Id).ToListAsync(ct)).ToLookup(d => d.AssetId);
        var lines = (await db.Runs.AsNoTracking().SelectMany(r => r.Lines.Where(l => ids == null || ids.Contains(l.AssetId)).Select(l => new { l.AssetId, r.EndDate, l.Amount })).ToListAsync(ct))
            .ToLookup(l => l.AssetId);
        // سال مالی همه سال‌ها از یک ماه شروع می‌شود
        var firstYear = await db.Periods.Select(p => (DateOnly?)p.YearStart).MinAsync(ct);
        var fiscalStart = firstYear is { } y ? PersianMonth.Of(y) : 0;
        return assets.Select(a =>
        {
            var own = docs[a.Id].ToList();
            var changes = own.Where(d => d.Kind == AssetDocKind.Improve).Select(d => new CostChange(EffectiveMonth(d.DocDate), d.Amount, d.AddedMonths ?? 0)).ToList();
            var calculator = new DepreciationCalculator(a.Method, a.LifeMonths, a.AnnualRate, a.SalvageValue, a.ServiceDate, a.OpeningDate, own.Single(d => d.Kind == AssetDocKind.Acquire).Amount, changes, fiscalStart);
            return new AssetState(a, own, lines[a.Id].Select(l => (PersianMonth.Of(l.EndDate), l.EndDate, l.Amount)).ToList(), calculator);
        }).ToList();
    }
}

/// <summary>
/// محاسبه استهلاک ماهانه و صدور سند ماه (بدهکار هزینه با عامل نوع و مرکز دارایی، بستانکار استهلاک انباشته نوع).
/// ماه‌ها پشت سر هم محاسبه می‌شوند؛ ماهی که دوره‌اش بسته است رد می‌شود و استهلاکش (مثل دارایی دیر ثبت‌شده) در اولین ماه باز می‌آید.
/// فقط آخرین محاسبه حذف یا دوباره محاسبه می‌شود.
/// </summary>
public class DepreciationService(IAssetsDbContext db, IVoucherPosting posting, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access)
{
    public async Task<List<DepreciationPeriodDto>> PeriodsAsync(short fiscalYearId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.DepreciationView);
        var periods = await db.Periods.Where(p => p.FiscalYearId == fiscalYearId).OrderBy(p => p.PeriodNo).ToListAsync(ct);
        var ids = periods.Select(p => p.Id).ToList();
        var runs = await db.Runs.AsNoTracking().Where(r => ids.Contains(r.FiscalPeriodId))
            .Select(r => new { r.Id, r.FiscalPeriodId, Count = r.Lines.Count, Amount = r.Lines.Sum(l => l.Amount) }).ToDictionaryAsync(r => r.FiscalPeriodId, ct);
        var vouchers = await posting.FindAsync(AssetDoc.Module, DepreciationRun.DocType, runs.Values.Select(r => (long)r.Id).ToList(), ct);
        var last = await LastAsync(ct);
        return periods.Select(p =>
        {
            var run = runs.GetValueOrDefault(p.Id);
            var v = run is null ? null : vouchers.GetValueOrDefault(run.Id);
            var isLast = run is not null && run.Id == last?.Id && v?.IsPermanent != true;
            return new DepreciationPeriodDto(p.Id, p.PeriodNo, p.Title, PersianDate.ToPersian(p.StartDate), PersianDate.ToPersian(p.EndDate), p.IsOpen, run?.Id, run?.Count ?? 0, run?.Amount,
                v is null ? null : new AssetVoucherDto(v.VoucherId, v.TempNo, v.VoucherNo, v.Status), p.IsOpen && (isLast || run is null && (last is null || p.StartDate > last.EndDate)), isLast);
        }).ToList();
    }

    /// <summary>محاسبه همه ماه‌های باز از بعد از آخرین محاسبه تا این دوره؛ هر ماه در تراکنش خودش. خود آخرین محاسبه هم دوباره محاسبه می‌شود.</summary>
    public async Task<List<DepreciationResultDto>> RunUpToAsync(int periodId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.DepreciationRun);
        var target = await db.Periods.FirstOrDefaultAsync(p => p.Id == periodId, ct) ?? throw new NotFoundException("دوره مالی پیدا نشد.");
        if (!target.IsOpen) throw new DomainException($"دوره «{target.Title}» باز نیست.");
        var last = await LastAsync(ct);
        if (last is not null && target.EndDate < last.EndDate)
            throw new DomainException($"استهلاک تا {PersianDate.ToPersian(last.EndDate)} محاسبه شده است؛ برای محاسبه دوباره این ماه، اول محاسبه‌های بعدی را از آخر حذف کنید.");
        if (last is not null && last.FiscalPeriodId == target.Id) return [await RunAsync(target, last.Id, ct)];

        var states = await AssetBook.LoadAsync(db, null, ct);
        var first = states.Where(s => s.Asset.Method != DepreciationMethod.None).Select(s => s.NextMonth).DefaultIfEmpty(int.MaxValue).Min();
        if (first > PersianMonth.Of(target.EndDate)) throw new DomainException("تا پایان این ماه دارایی استهلاک‌پذیری نیست.");
        var from = last?.EndDate ?? DateOnly.MinValue;
        var periods = (await db.Periods.Where(p => p.StartDate > from && p.EndDate <= target.EndDate && p.IsOpen).OrderBy(p => p.StartDate).ToListAsync(ct))
            .Where(p => PersianMonth.Of(p.EndDate) >= first).ToList();
        var results = new List<DepreciationResultDto>();
        foreach (var p in periods) results.Add(await RunAsync(p, null, ct));
        return results;
    }

    private async Task<DepreciationResultDto> RunAsync(PeriodRef period, int? replace, CancellationToken ct)
    {
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("asset-depreciation", ct);
        if (replace is int old) await RemoveAsync(old, ct);
        if (await db.Runs.AnyAsync(r => r.EndDate >= period.EndDate, ct)) throw new DomainException($"استهلاک دوره «{period.Title}» را کاربر دیگری همین حالا محاسبه کرده است.");

        var month = PersianMonth.Of(period.EndDate);
        var groups = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, ct);
        var run = new DepreciationRun(period.Id, period.StartDate, period.EndDate, user.UserId, clock.GetUtcNow().UtcDateTime);
        var expenses = new Dictionary<(int Factor, int Center, int? Account), decimal>();
        var accumulated = new Dictionary<int, decimal>();
        foreach (var s in await AssetBook.LoadAsync(db, null, ct))
        {
            var (amount, months) = s.Compute(month);
            if (amount <= 0) continue;
            var center = s.CenterAt(period.EndDate) ?? throw new DomainException($"دارایی {s.Asset.Code} «{s.Asset.Title}» مرکز هزینه ندارد.");
            var group = groups[s.Asset.GroupId];
            run.Add(s.Asset.Id, months, amount, center);
            var key = (group.CostFactorId!.Value, center, group.ExpenseAccountId);
            expenses[key] = expenses.GetValueOrDefault(key) + amount;
            accumulated[group.AccumulatedAccountId!.Value] = accumulated.GetValueOrDefault(group.AccumulatedAccountId.Value) + amount;
        }
        db.Add(run);
        await db.SaveChangesAsync(ct);
        if (run.Lines.Count > 0)
        {
            var lines = expenses.Select(e => new PostingLine(e.Key.Account is null ? "expense" : "expense_account", e.Value,
                    [new PostingDetail(PostingDetailKind.CostFactor, e.Key.Factor), new PostingDetail(PostingDetailKind.CostCenter, e.Key.Center)], $"استهلاک {period.Title}", AccountId: e.Key.Account))
                .Concat(accumulated.Select(a => new PostingLine("accumulated", a.Value, [], $"استهلاک {period.Title}", AccountId: a.Key))).ToList();
            await posting.PostAsync(new PostingRequest(AssetDoc.Module, DepreciationRun.DocType, run.Id, period.EndDate, $"استهلاک دارایی‌های ثابت {period.Title}", lines), ct);
        }
        await tx.CommitAsync(ct);
        return new DepreciationResultDto(period.Title, run.Lines.Count, run.Lines.Sum(l => l.Amount), run.Lines.Count(l => l.Months > 1));
    }

    /// <summary>حذف آخرین محاسبه و سندش.</summary>
    public async Task DeleteLastAsync(int runId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.DepreciationRun);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("asset-depreciation", ct);
        var last = await LastAsync(ct);
        if (last?.Id != runId) throw new DomainException("فقط آخرین محاسبه استهلاک حذف می‌شود؛ محاسبه‌ها را از آخر حذف کنید.");
        // خروج، استهلاک را تا ماه پیش از خودش لازم دارد
        if (await db.Docs.Where(d => (d.Kind == AssetDocKind.Sale || d.Kind == AssetDocKind.Scrap) && d.DocDate > last.EndDate)
                .Where(d => db.Runs.Any(r => r.Id == runId && r.Lines.Any(l => l.AssetId == d.AssetId))).Select(d => (int?)d.AssetId).FirstOrDefaultAsync(ct) is int assetId)
        {
            var code = await db.Assets.Where(a => a.Id == assetId).Select(a => a.Code).FirstAsync(ct);
            throw new DomainException($"دارایی {code} بعد از این ماه خارج شده و سود و زیانش با این استهلاک حساب شده است؛ اول فروش یا کنارگذاری آن را حذف کنید.");
        }
        await RemoveAsync(runId, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>ریز استهلاک یک ماه: نوع و دارایی.</summary>
    public async Task<ReportTable> DetailAsync(int runId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.DepreciationView);
        var run = await db.Runs.AsNoTracking().Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == runId, ct) ?? throw new NotFoundException("محاسبه استهلاک پیدا نشد.");
        var period = await db.Periods.Where(p => p.Id == run.FiscalPeriodId).Select(p => p.Title).FirstAsync(ct);
        var ids = run.Lines.Select(l => l.AssetId).ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var groups = await db.Groups.ToDictionaryAsync(g => g.Id, g => g.Title, ct);
        var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var rows = ReportBuilder.TwoLevel(run.Lines, l => assets[l.AssetId].GroupId, g => groups[g], l => l.AssetId, a => $"{assets[a].Code} - {assets[a].Title}",
        [
            new Measure<DepreciationLine>("center", x => x.Count == 1 ? centers.GetValueOrDefault(x[0].CenterId) : null),
            new("count", x => (decimal)x.Count), new("late", x => x.Count(l => l.Months > 1) is > 0 and var n ? (decimal)n : null), new("amount", x => x.Sum(l => l.Amount)),
        ]);
        return new ReportTable($"استهلاک {period}", [$"{PersianDate.ToPersian(run.StartDate)} تا {PersianDate.ToPersian(run.EndDate)}"],
            [new("title", "نوع / دارایی"), new("center", "مرکز هزینه"), new("count", "تعداد دارایی", ReportColumnKind.Number), new("late", "با ماه عقب‌افتاده", ReportColumnKind.Number), new("amount", "استهلاک", ReportColumnKind.Amount)],
            rows, ChildTitle: "به تفکیک دارایی");
    }

    private Task<DepreciationRun?> LastAsync(CancellationToken ct) => db.Runs.AsNoTracking().OrderByDescending(r => r.EndDate).FirstOrDefaultAsync(ct);

    private async Task RemoveAsync(int runId, CancellationToken ct)
    {
        var run = await db.Runs.Include(r => r.Lines).FirstAsync(r => r.Id == runId, ct);
        await posting.UnpostAsync(AssetDoc.Module, DepreciationRun.DocType, runId, ct);
        db.Remove(run);
        await db.SaveChangesAsync(ct);
    }
}
