using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Application.Closing;
using Erp.Accounting.Application.Details;
using Erp.Accounting.Contracts;
using Erp.Accounting.Domain.Details;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Posting;

/// <summary>
/// منفی شدن صندوق، حساب بانکی یا تنخواه: بعد از ثبت، اصلاح یا حذف هر سند (خودکار یا موقت کردن سند دستی) مانده پایان هر روز از نو
/// حساب می‌شود. اگر این تغییر مانده روزی را به زیر صفر ببرد یا منفی‌تر کند، طبق تنظیم همان صندوق رد یا از کاربر پرسیده می‌شود.
/// تغییری که مانده منفی قبلی را بهتر می‌کند مزاحم کاربر نمی‌شود. داخل تراکنش و بعد از SaveChanges صدا زده شود.
/// </summary>
public class FundGuard(IAccountingDbContext db, IEnumerable<IFundPolicies> policies, Confirmations confirmations)
{
    /// <param name="Foreign">مبلغ ارزی با همان علامت؛ صندوق ارزی با همین سنجیده می‌شود، نه ریال.</param>
    public sealed record Line(int AccountId, int? DetailId, DateOnly Date, decimal Net, decimal Foreign);

    /// <summary>اثر سند بر مانده‌ها؛ پیش‌نویس و باطل اثری ندارد.</summary>
    public static List<Line> Of(Voucher? v) => v is null || v.Status is not (VoucherStatus.Temporary or VoucherStatus.Permanent) ? []
        : v.Lines.Select(l => new Line(l.AccountId, l.Detail1Id, v.VoucherDate, l.Debit - l.Credit, l.Debit > 0 ? l.CurrencyAmount ?? 0 : -(l.CurrencyAmount ?? 0))).ToList();

    public async Task CheckAsync(IReadOnlyCollection<Line> before, IReadOnlyCollection<Line> after, CancellationToken ct)
    {
        var changes = after.Concat(before.Select(l => l with { Net = -l.Net, Foreign = -l.Foreign })).Where(l => l.DetailId is not null)
            .GroupBy(l => (l.AccountId, DetailId: l.DetailId!.Value, l.Date)).Select(g => (g.Key.AccountId, g.Key.DetailId, g.Key.Date, Net: g.Sum(l => l.Net), Foreign: g.Sum(l => l.Foreign)))
            .Where(x => x.Net != 0 || x.Foreign != 0).ToList();
        if (changes.Count == 0) return;

        var ids = changes.Select(c => c.DetailId).Distinct().ToList();
        var funds = await (from d in db.DetailAccounts.AsNoTracking()
                           join t in db.DetailTypes on d.DetailTypeId equals t.Id
                           where ids.Contains(d.Id) && d.SourceModule == TreasuryDetailLinks.SourceModule && d.SourceEntityId != null
                           select new { d.Id, Entity = (int)d.SourceEntityId!.Value, t.SystemKey, d.CurrencyId, Currency = db.Currencies.Where(c => c.Id == d.CurrencyId).Select(c => c.Title).FirstOrDefault() }).ToListAsync(ct);
        foreach (var fund in funds)
        {
            var kind = fund.SystemKey switch
            {
                DetailSystemKeys.Cash => TreasuryDetailKind.CashBox,
                DetailSystemKeys.Bank => TreasuryDetailKind.BankAccount,
                DetailSystemKeys.Imprest => TreasuryDetailKind.Imprest,
                _ => (TreasuryDetailKind?)null
            };
            if (kind is not { } k) continue;
            var accounts = await TreasuryDetailLinks.CashAccountsAsync(db, k, ct);
            var foreign = fund.CurrencyId is not null;
            var mine = changes.Where(c => accounts.Contains(c.AccountId) && c.DetailId == fund.Id).Select(c => (c.Date, Net: foreign ? c.Foreign : c.Net)).Where(c => c.Net != 0).OrderBy(c => c.Date).ToList();
            if (mine.Count == 0) continue;
            (string Title, FundPolicy Policy)? found = null;
            foreach (var p in policies) found ??= await p.GetAsync(k, fund.Entity, ct);
            if (found is not { } f || f.Policy == FundPolicy.Allow) continue;
            if (await WorstAsync(accounts, fund.Id, foreign, mine, ct) is not var (day, balance)) continue;

            var message = $"مانده «{f.Title}» در تاریخ {PersianDate.ToPersian(day)} به منفی {-balance:#,0.####} {fund.Currency ?? "ریال"} می‌رسد";
            if (f.Policy == FundPolicy.Block)
                throw new DomainException($"{message}؛ طبق تعریف خزانه‌داری منفی نمی‌شود. تاریخ و مبلغ را بررسی کنید یا اول دریافت و انتقال وجه را ثبت کنید.");
            confirmations.Demand($"fund:{k}:{fund.Entity}", $"{message}. باز هم ثبت شود؟");
        }
    }

    /// <summary>اولین روزی که مانده پایان روز منفی است و این تغییر آن را کمتر کرده است.</summary>
    private async Task<(DateOnly Day, decimal Balance)?> WorstAsync(List<int> accounts, int detailId, bool foreign, List<(DateOnly Date, decimal Net)> changes, CancellationToken ct)
    {
        var days = await (from l in db.VoucherLines.AsNoTracking()
                          join v in db.Vouchers on l.VoucherId equals v.Id
                          where accounts.Contains(l.AccountId) && l.Detail1Id == detailId
                                && (v.Status == VoucherStatus.Temporary || v.Status == VoucherStatus.Permanent)
                                && v.Type != VoucherType.Closing && !(v.Type == VoucherType.Opening && v.SourceModule == ClosingService.Module)
                          group foreign ? (l.Debit > 0 ? l.CurrencyAmount ?? 0 : -(l.CurrencyAmount ?? 0)) : l.Debit - l.Credit by v.VoucherDate into g
                          select new { Date = g.Key, Net = g.Sum() }).ToDictionaryAsync(x => x.Date, x => x.Net, ct);
        var delta = changes.GroupBy(c => c.Date).ToDictionary(g => g.Key, g => g.Sum(c => c.Net));
        decimal balance = 0, change = 0;
        foreach (var day in days.Keys.Union(delta.Keys).Order())
        {
            balance += days.GetValueOrDefault(day);
            change += delta.GetValueOrDefault(day);
            if (balance < 0 && change < 0) return (day, balance);
        }
        return null;
    }
}
