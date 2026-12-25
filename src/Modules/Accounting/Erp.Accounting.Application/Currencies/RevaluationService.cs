using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Contracts;
using Erp.Accounting.Domain.BaseData;
using Erp.Accounting.Domain.ChartOfAccounts;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Currencies;

/// <param name="Amount">مانده ارزی؛ مثبت بدهکار.</param>
/// <param name="Rials">مانده دفتری ریالی همان ردیف‌ها.</param>
/// <param name="Difference">مبلغی که سند تسعیر به مانده اضافه می‌کند؛ مثبت = سود.</param>
public sealed record RevaluationRowDto(int AccountId, string AccountCode, string AccountTitle, string Details, short CurrencyId, string Currency, FxRevaluation Kind, decimal Amount, decimal Rials, decimal Rate, decimal Value, decimal Difference);

public sealed record RevaluationRateInput(short CurrencyId, decimal Rate);

public sealed record RevaluationPreviewDto(List<RevaluationRowDto> Rows, List<RevaluationRateDto> Rates);

/// <param name="Rate">نرخ به‌کاررفته؛ خالی = برای این ارز نرخی ثبت نشده و باید وارد شود.</param>
public sealed record RevaluationRateDto(short CurrencyId, string Currency, decimal? Rate);

public sealed record RevaluationDto(int Id, int DocNo, string Date, string? Description, string Rates, decimal Gain, decimal Loss, long? VoucherId, int? TempNo, byte? VoucherStatus, bool IsLast);

public sealed record FxAccountDto(int Id, string Code, string Title, FxRevaluation Kind);

/// <summary>
/// تسعیر مانده‌های ارزی: ارزش مانده هر حساب با نرخ روز منهای مانده دفتری‌اش سود یا زیان است. سود و زیان تسویه‌شده (مثلاً پرداخت بدهی با نرخ دیگر) هم
/// همین‌جا شناسایی می‌شود، چون مانده ارزی صفر با مانده ریالی غیرصفر می‌ماند.
/// </summary>
public class RevaluationService(IAccountingDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, CurrencyService currencies)
{
    private sealed record Row(int AccountId, int?[] Details, short CurrencyId, decimal Amount, decimal Rials);

    /// <param name="rates">نرخ‌های کاربر؛ ارزی که نیامده آخرین نرخ ثبت‌شده را می‌گیرد.</param>
    public async Task<RevaluationPreviewDto> PreviewAsync(string date, List<RevaluationRateInput>? rates, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.Revalue);
        var (rows, accounts, used, names) = await ComputeAsync(PersianDate.Parse(date), rates, ct);
        var detailIds = rows.SelectMany(r => r.Details).OfType<int>().Distinct().ToList();
        var details = await db.DetailAccounts.AsNoTracking().Where(d => detailIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => $"{d.Code} {d.Title}", ct);
        return new RevaluationPreviewDto(
            rows.Select(r =>
            {
                var a = accounts[r.AccountId];
                var rate = used.GetValueOrDefault(r.CurrencyId);
                var value = rate is null ? r.Rials : CurrencyMath.Rials(r.Amount, rate.Value);
                return new RevaluationRowDto(a.Id, a.Code, a.Title, string.Join(" / ", r.Details.OfType<int>().Select(d => details.GetValueOrDefault(d, "?"))), r.CurrencyId, names[r.CurrencyId], a.FxRevaluation,
                    r.Amount, r.Rials, rate ?? 0, value, value - r.Rials);
            }).OrderBy(r => r.AccountCode).ThenBy(r => r.Details).ToList(),
            used.Select(u => new RevaluationRateDto(u.Key, names[u.Key], u.Value)).OrderBy(u => u.CurrencyId).ToList());
    }

    public async Task<int> RunAsync(string date, List<RevaluationRateInput>? rates, string? description, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.Revalue);
        var day = PersianDate.Parse(date);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:Revaluation", ct);
        if (await db.Revaluations.OrderByDescending(r => r.DocNo).Select(r => new { r.DocNo, r.RunDate }).FirstOrDefaultAsync(ct) is { } last && day < last.RunDate)
            throw new DomainException($"آخرین تسعیر (شماره {last.DocNo:000000}) در تاریخ {PersianDate.ToPersian(last.RunDate)} است؛ تاریخ تازه پیش از آن نیست. اول آن را حذف کنید.");
        var (rows, accounts, used, names) = await ComputeAsync(day, rates, ct);
        foreach (var (currency, rate) in used)
            if (rate is null) throw new DomainException($"نرخ {names[currency]} را وارد کنید.");
        var changes = rows.Select(r => (Row: r, Rate: used[r.CurrencyId]!.Value, Diff: CurrencyMath.Rials(r.Amount, used[r.CurrencyId]!.Value) - r.Rials)).Where(x => x.Diff != 0).ToList();
        if (changes.Count == 0) throw new DomainException("مانده دفتری همه حساب‌های ارزی با این نرخ‌ها یکی است؛ سندی لازم نیست.");

        var year = await db.FiscalYears.Include(f => f.Periods).FirstOrDefaultAsync(f => f.StartDate <= day && f.EndDate >= day, ct)
                   ?? throw new DomainException($"برای تاریخ {PersianDate.ToPersian(day)} سال مالی تعریف نشده است.");
        var template = await db.PostingTemplates.Include(t => t.Lines).AsNoTracking().FirstOrDefaultAsync(t => t.SourceDocType == Revaluation.DocType, ct) ?? throw new DomainException("الگوی سند «تسعیر ارز» تعریف نشده است.");
        var resultIds = template.Lines.Select(l => l.AccountId).OfType<int>().ToList();
        var results = await db.Accounts.Include(a => a.DetailLevels).AsNoTracking().Where(a => resultIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        Account Result(FxRevaluation kind) => template.Line(kind == FxRevaluation.Operating ? "operating" : "nonoperating").AccountId is int id && results.TryGetValue(id, out var a)
            ? a : throw new DomainException("معین سود (زیان) تسعیر در الگوی سند تعیین نشده است.");

        var now = clock.GetUtcNow().UtcDateTime;
        var applied = used.Where(u => changes.Any(c => c.Row.CurrencyId == u.Key)).Select(u => (u.Key, u.Value!.Value));
        var run = new Revaluation((await db.Revaluations.MaxAsync(r => (int?)r.DocNo, ct) ?? 0) + 1, day, description, applied, user.UserId, now);
        db.Revaluations.Add(run);
        await db.SaveChangesAsync(ct);

        await uow.LockAsync(VoucherLocks.TempNo(year.Id), ct);
        var tempNo = (await db.Vouchers.Where(v => v.FiscalYearId == year.Id).MaxAsync(v => (int?)v.TempNo, ct) ?? 0) + 1;
        var voucher = Voucher.Create(year, tempNo, day, $"تسعیر ارز {run.DocNo:000000}" + (run.Description is { } d ? $" - {d}" : ""), user.UserId, now, VoucherType.Normal,
            new SourceDocument(Revaluation.Module, Revaluation.DocType, run.Id));
        foreach (var (row, rate, diff) in changes)
            voucher.AddRevaluationLine(accounts[row.AccountId], row.Details, Math.Max(diff, 0), Math.Max(-diff, 0), row.CurrencyId, rate,
                row.Amount == 0 ? $"تفاوت نرخ تسویه‌شده {names[row.CurrencyId]}" : $"تسعیر {Math.Abs(row.Amount):#,0.####} {names[row.CurrencyId]} با نرخ {rate:#,0.######}");
        foreach (var g in changes.GroupBy(c => (Kind: accounts[c.Row.AccountId].FxRevaluation, c.Row.CurrencyId, Gain: c.Diff > 0)))
        {
            var sum = Math.Abs(g.Sum(c => c.Diff));
            voucher.AddLine(Result(g.Key.Kind), [], g.Key.Gain ? 0 : sum, g.Key.Gain ? sum : 0, new LineExtras($"{(g.Key.Gain ? "سود" : "زیان")} تسعیر {names[g.Key.CurrencyId]}"));
        }
        db.Vouchers.Add(voucher);
        await db.SaveChangesAsync(ct);
        voucher.MarkTemporary();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return run.Id;
    }

    public async Task<List<RevaluationDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(AccountingPermissions.Revalue);
        var runs = await db.Revaluations.Include(r => r.Rates).AsNoTracking().OrderByDescending(r => r.DocNo).ToListAsync(ct);
        var names = await db.Currencies.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var vouchers = await db.Vouchers.AsNoTracking().Where(v => v.SourceModule == Revaluation.Module && v.SourceDocType == Revaluation.DocType && v.Status != VoucherStatus.Void)
            .Select(v => new
            {
                DocId = (int)v.SourceDocumentId!.Value, v.Id, v.TempNo, v.Status,
                Gain = v.Lines.Where(l => l.CurrencyId == null).Sum(l => l.Credit), Loss = v.Lines.Where(l => l.CurrencyId == null).Sum(l => l.Debit),
            }).ToDictionaryAsync(v => v.DocId, ct);
        return runs.Select((r, i) =>
        {
            var v = vouchers.GetValueOrDefault(r.Id);
            return new RevaluationDto(r.Id, r.DocNo, PersianDate.ToPersian(r.RunDate), r.Description, string.Join("، ", r.Rates.Select(x => $"{names.GetValueOrDefault(x.CurrencyId, "?")} {x.Rate:#,0.######}")),
                v?.Gain ?? 0, v?.Loss ?? 0, v?.Id, v?.TempNo, (byte?)v?.Status, i == 0);
        }).ToList();
    }

    /// <summary>فقط آخرین تسعیر، تا وقتی سندش دائم نشده است.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.Revalue);
        await using var tx = await uow.BeginAsync(ct);
        var run = await db.Revaluations.Include(r => r.Rates).FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("تسعیر پیدا نشد.");
        if (await db.Revaluations.AnyAsync(r => r.DocNo > run.DocNo, ct)) throw new DomainException("فقط آخرین تسعیر حذف می‌شود؛ تسعیرهای بعدی روی مانده این یکی حساب شده‌اند.");
        var voucher = await db.Vouchers.Include(v => v.Lines)
            .FirstOrDefaultAsync(v => v.SourceModule == Revaluation.Module && v.SourceDocType == Revaluation.DocType && v.SourceDocumentId == id && v.Status != VoucherStatus.Void, ct);
        if (voucher?.Status == VoucherStatus.Permanent) throw new DomainException($"سند تسعیر (شماره {voucher.VoucherNo}) دائم شده است و حذف نمی‌شود.");
        if (voucher is not null) db.Vouchers.Remove(voucher);
        db.Revaluations.Remove(run);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ---------- معین‌های قابل تسعیر ----------

    /// <summary>معین‌هایی که تسعیر می‌شوند یا گردش ارزی دارند.</summary>
    public async Task<List<FxAccountDto>> AccountsAsync(CancellationToken ct)
    {
        access.Demand(AccountingPermissions.Revalue);
        return await db.Accounts.AsNoTracking()
            .Where(a => a.Level == AccountLevel.Subsidiary && a.Type == AccountType.BalanceSheet && (a.FxRevaluation != FxRevaluation.None || db.VoucherLines.Any(l => l.AccountId == a.Id && l.CurrencyId != null)))
            .OrderBy(a => a.Code).Select(a => new FxAccountDto(a.Id, a.Code, a.Title, a.FxRevaluation)).ToListAsync(ct);
    }

    public async Task SetAccountAsync(string code, FxRevaluation kind, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.AccountEdit);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Code == code.Trim(), ct) ?? throw new DomainException($"معین {code} پیدا نشد.");
        account.SetFxRevaluation(kind);
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------

    private async Task<(List<Row> Rows, Dictionary<int, Account> Accounts, Dictionary<short, decimal?> Rates, Dictionary<short, string> Names)> ComputeAsync(
        DateOnly day, List<RevaluationRateInput>? given, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.FxRevaluation != FxRevaluation.None).ToDictionaryAsync(a => a.Id, ct);
        var ids = accounts.Keys.ToList();
        var rows = (await db.CurrencyLines(day).Where(l => ids.Contains(l.AccountId))
                .GroupBy(l => new { l.AccountId, l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id, l.CurrencyId })
                .Select(g => new { g.Key, Amount = g.Sum(l => l.Debit > 0 ? l.CurrencyAmount!.Value : -l.CurrencyAmount!.Value), Rials = g.Sum(l => l.Debit - l.Credit) }).ToListAsync(ct))
            .Where(r => r.Amount != 0 || r.Rials != 0)
            .Select(r => new Row(r.Key.AccountId, [r.Key.Detail1Id, r.Key.Detail2Id, r.Key.Detail3Id, r.Key.Detail4Id, r.Key.Detail5Id, r.Key.Detail6Id], r.Key.CurrencyId!.Value, r.Amount, r.Rials)).ToList();
        var names = await db.Currencies.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var rates = new Dictionary<short, decimal?>();
        foreach (var c in rows.Select(r => r.CurrencyId).Distinct())
        {
            var mine = given?.FirstOrDefault(g => g.CurrencyId == c)?.Rate;
            if (mine < 0) throw new DomainException("نرخ ارز منفی نیست.");
            rates[c] = mine > 0 ? mine : await currencies.RateAsync(c, day, ct);
        }
        return (rows, accounts, rates, names);
    }
}
