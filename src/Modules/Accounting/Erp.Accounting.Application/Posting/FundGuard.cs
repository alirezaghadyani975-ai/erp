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
    public sealed record Line(int AccountId, int? DetailId, DateOnly Date, decimal Net);

    /// <summary>اثر سند بر مانده‌ها؛ پیش‌نویس و باطل اثری ندارد.</summary>
    public static List<Line> Of(Voucher? v) => v is null || v.Status is not (VoucherStatus.Temporary or VoucherStatus.Permanent) ? []
        : v.Lines.Select(l => new Line(l.AccountId, l.Detail1Id, v.VoucherDate, l.Debit - l.Credit)).ToList();

    public async Task CheckAsync(IReadOnlyCollection<Line> before, IReadOnlyCollection<Line> after, CancellationToken ct)
    {
        var changes = after.Concat(before.Select(l => l with { Net = -l.Net })).Where(l => l.DetailId is not null)
            .GroupBy(l => (l.AccountId, DetailId: l.DetailId!.Value, l.Date)).Select(g => (g.Key.AccountId, g.Key.DetailId, g.Key.Date, Net: g.Sum(l => l.Net)))
            .Where(x => x.Net != 0).ToList();
        if (changes.Count == 0) return;

        var ids = changes.Select(c => c.DetailId).Distinct().ToList();
        var funds = await (from d in db.DetailAccounts.AsNoTracking()
                           join t in db.DetailTypes on d.DetailTypeId equals t.Id
                           where ids.Contains(d.Id) && d.SourceModule == TreasuryDetailLinks.SourceModule && d.SourceEntityId != null
                           select new { d.Id, Entity = (int)d.SourceEntityId!.Value, t.SystemKey }).ToListAsync(ct);
        foreach (var fund in funds)
        {
            var kind = fund.SystemKey switch
            {
                DetailSystemKeys.Cash => TreasuryDetailKind.CashBox,
                DetailSystemKeys.Bank => TreasuryDetailKind.BankAccount,
                DetailSystemKeys.Imprest => TreasuryDetailKind.Imprest,
                _ => (TreasuryDetailKind?)null
            };
            if (kind is not { } k || await TreasuryDetailLinks.CashAccountAsync(db, k, ct) is not int account) continue;
            var mine = changes.Where(c => c.AccountId == account && c.DetailId == fund.Id).OrderBy(c => c.Date).ToList();
            if (mine.Count == 0) continue;
            (string Title, FundPolicy Policy)? found = null;
            foreach (var p in policies) found ??= await p.GetAsync(k, fund.Entity, ct);
            if (found is not { } f || f.Policy == FundPolicy.Allow) continue;
            if (await WorstAsync(account, fund.Id, mine.Select(c => (c.Date, c.Net)).ToList(), ct) is not var (day, balance)) continue;

            var message = $"مانده «{f.Title}» در تاریخ {PersianDate.ToPersian(day)} به منفی {-balance:#,0} ریال می‌رسد";
            if (f.Policy == FundPolicy.Block)
                throw new DomainException($"{message}؛ طبق تعریف خزانه‌داری منفی نمی‌شود. تاریخ و مبلغ را بررسی کنید یا اول دریافت و انتقال وجه را ثبت کنید.");
            confirmations.Demand($"fund:{k}:{fund.Entity}", $"{message}. باز هم ثبت شود؟");
        }
    }

    /// <summary>اولین روزی که مانده پایان روز منفی است و این تغییر آن را کمتر کرده است.</summary>
    private async Task<(DateOnly Day, decimal Balance)?> WorstAsync(int accountId, int detailId, List<(DateOnly Date, decimal Net)> changes, CancellationToken ct)
    {
        var days = await (from l in db.VoucherLines.AsNoTracking()
                          join v in db.Vouchers on l.VoucherId equals v.Id
                          where l.AccountId == accountId && l.Detail1Id == detailId
                                && (v.Status == VoucherStatus.Temporary || v.Status == VoucherStatus.Permanent)
                                && v.Type != VoucherType.Closing && !(v.Type == VoucherType.Opening && v.SourceModule == ClosingService.Module)
                          group new { l.Debit, l.Credit } by v.VoucherDate into g
                          select new { Date = g.Key, Net = g.Sum(x => x.Debit - x.Credit) }).ToDictionaryAsync(x => x.Date, x => x.Net, ct);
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
