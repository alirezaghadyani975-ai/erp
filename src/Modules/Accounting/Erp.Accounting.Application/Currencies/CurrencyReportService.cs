using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Contracts;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Currencies;

/// <param name="DetailCode">کد تفصیلی (شخص، بانک، پرونده)؛ برای گردش ارزی الزامی است.</param>
public sealed record CurrencyReportFilter(string? From, string? To, short? CurrencyId = null, string? AccountCode = null, string? DetailCode = null);

/// <summary>مانده و گردش ارزی حساب‌ها از سندهای موقت و دائم همه سال‌ها.</summary>
public class CurrencyReportService(IAccountingDbContext db, IAccessControl access, CurrencyService currencies)
{
    public static readonly (string Key, string Title, string Help)[] Types =
    [
        ("balances", "مانده ارزی حساب‌ها", "هر معین و زیرش هر طرف حساب: مانده ارزی، مانده ریالی دفتر و ارزش با آخرین نرخ ثبت‌شده. «تفاوت» همان چیزی است که تسعیر ثبت می‌کند."),
        ("ledger", "گردش ارزی", "ردیف‌های ارزی یک تفصیلی با مانده ارزی و ریالی پس از هر ردیف."),
    ];

    public async Task<ReportTable> RunAsync(string type, CurrencyReportFilter f, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyReport);
        var to = PersianDate.TryParse(f.To, out var t) ? t : DateOnly.MaxValue;
        DateOnly? from = PersianDate.TryParse(f.From, out var d) ? d : null;
        return type == "ledger" ? await LedgerAsync(f, from, to, ct) : await BalancesAsync(f, to, ct);
    }

    private async Task<ReportTable> BalancesAsync(CurrencyReportFilter f, DateOnly to, CancellationToken ct)
    {
        var rows = await db.CurrencyLines(to).Where(l => f.CurrencyId == null || l.CurrencyId == f.CurrencyId)
            .GroupBy(l => new { l.AccountId, l.Detail1Id, l.CurrencyId })
            .Select(g => new { g.Key, Fx = g.Sum(l => l.Debit > 0 ? l.CurrencyAmount!.Value : -l.CurrencyAmount!.Value), Rials = g.Sum(l => l.Debit - l.Credit) }).ToListAsync(ct);
        var accountIds = rows.Select(r => r.Key.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var detailIds = rows.Select(r => r.Key.Detail1Id).OfType<int>().Distinct().ToList();
        var details = await db.DetailAccounts.AsNoTracking().Where(x => detailIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var names = await db.Currencies.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var rates = new Dictionary<short, decimal?>();
        foreach (var c in rows.Select(r => r.Key.CurrencyId!.Value).Distinct()) rates[c] = await currencies.RateAsync(c, to, ct);

        ReportRow Row(string code, string title, short currency, decimal fx, decimal rials, List<ReportRow>? children)
        {
            decimal? value = rates[currency] is { } rate ? CurrencyMath.Rials(fx, rate) : null;
            return new ReportRow(new Dictionary<string, object?>
            {
                ["code"] = code, ["title"] = title, ["currency"] = names[currency], ["fx"] = fx, ["rials"] = rials, ["avg"] = fx == 0 ? null : Math.Round(rials / fx, 2), ["rate"] = rates[currency], ["value"] = value, ["diff"] = value - rials,
            }, children);
        }

        var accountCode = f.AccountCode?.Trim();
        var result = rows.Where(r => r.Fx != 0 || r.Rials != 0)
            .Where(r => string.IsNullOrEmpty(accountCode) || accounts[r.Key.AccountId].Code.StartsWith(accountCode, StringComparison.Ordinal))
            .Where(r => string.IsNullOrWhiteSpace(f.DetailCode) || (r.Key.Detail1Id is int id && details[id].Code == f.DetailCode.Trim()))
            .GroupBy(r => (r.Key.AccountId, CurrencyId: r.Key.CurrencyId!.Value)).OrderBy(g => accounts[g.Key.AccountId].Code).ThenBy(g => g.Key.CurrencyId)
            .Select(g => Row(accounts[g.Key.AccountId].Code, accounts[g.Key.AccountId].Title, g.Key.CurrencyId, g.Sum(r => r.Fx), g.Sum(r => r.Rials),
                g.Select(r => (Detail: r.Key.Detail1Id is int id ? details[id] : null, r.Fx, r.Rials)).OrderBy(r => r.Detail?.Code, StringComparer.Ordinal)
                    .Select(r => Row(r.Detail?.Code ?? "", r.Detail?.Title ?? "بدون تفصیلی", g.Key.CurrencyId, r.Fx, r.Rials, null)).ToList())).ToList();

        List<string> notes = ["مانده مثبت = بدهکار، منفی = بستانکار."];
        if (PersianDate.TryParse(f.To, out _)) notes.Insert(0, $"تا {f.To}");
        return new ReportTable("مانده ارزی حساب‌ها", notes,
            [new("code", "کد", ReportColumnKind.Code), new("title", "معین / طرف حساب"), new("currency", "ارز"), new("fx", "مانده ارزی", ReportColumnKind.Number, Sum: false), new("rials", "مانده ریالی", ReportColumnKind.Amount),
             new("avg", "نرخ دفتری", ReportColumnKind.Number, Sum: false), new("rate", "آخرین نرخ", ReportColumnKind.Number, Sum: false), new("value", "ارزش با آخرین نرخ", ReportColumnKind.Amount), new("diff", "تفاوت", ReportColumnKind.Amount)],
            result, ChildTitle: "طرف حساب‌ها");
    }

    private async Task<ReportTable> LedgerAsync(CurrencyReportFilter f, DateOnly? from, DateOnly to, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(f.DetailCode)) throw new DomainException("برای گردش ارزی، تفصیلی (شخص، بانک، صندوق یا پرونده) را انتخاب کنید.");
        var detailCode = f.DetailCode.Trim();
        var detail = await db.DetailAccounts.AsNoTracking().FirstOrDefaultAsync(d => d.Code == detailCode, ct) ?? throw new DomainException($"تفصیلی {f.DetailCode} پیدا نشد.");
        var accountCode = f.AccountCode?.Trim() ?? "";
        var lines = await (from l in db.CurrencyLines(to)
                           join v in db.Vouchers on l.VoucherId equals v.Id
                           join a in db.Accounts on l.AccountId equals a.Id
                           join c in db.Currencies on l.CurrencyId equals c.Id
                           where (l.Detail1Id == detail.Id || l.Detail2Id == detail.Id || l.Detail3Id == detail.Id) && (f.CurrencyId == null || l.CurrencyId == f.CurrencyId) && a.Code.StartsWith(accountCode)
                           orderby v.VoucherDate, v.TempNo, l.RowNo
                           select new { v.VoucherDate, v.TempNo, AccountCode = a.Code, AccountTitle = a.Title, l.Description, Currency = c.Title, l.CurrencyId, l.CurrencyAmount, l.ExchangeRate, l.Debit, l.Credit }).ToListAsync(ct);
        var rows = new List<ReportRow>();
        foreach (var g in lines.GroupBy(l => (l.AccountCode, l.CurrencyId)).OrderBy(g => g.Key.AccountCode, StringComparer.Ordinal))
        {
            var before = g.Where(l => l.VoucherDate < from).ToList();
            var shown = g.Where(l => from is null || l.VoucherDate >= from).ToList();
            var fx = before.Sum(l => l.Debit > 0 ? l.CurrencyAmount!.Value : -l.CurrencyAmount!.Value);
            var rials = before.Sum(l => l.Debit - l.Credit);
            var children = new List<ReportRow>();
            if (before.Count > 0) children.Add(Line("", "", "مانده از قبل", null, null, null, 0, 0, fx, rials));
            foreach (var l in shown)
            {
                var amount = l.CurrencyAmount!.Value;
                (fx, rials) = (fx + (l.Debit > 0 ? amount : -amount), rials + l.Debit - l.Credit);
                children.Add(Line(PersianDate.ToPersian(l.VoucherDate), l.TempNo.ToString(), l.Description, l.Debit > 0 ? amount : null, l.Credit > 0 ? amount : null, l.ExchangeRate, l.Debit, l.Credit, fx, rials));
            }
            rows.Add(Line("", "", $"{g.Key.AccountCode} {g.First().AccountTitle} ({g.First().Currency})", shown.Where(l => l.Debit > 0).Sum(l => l.CurrencyAmount), shown.Where(l => l.Credit > 0).Sum(l => l.CurrencyAmount), null,
                shown.Sum(l => l.Debit), shown.Sum(l => l.Credit), fx, rials, children));
        }
        List<string> notes = [];
        if (from is not null) notes.Add($"از {f.From}");
        if (PersianDate.TryParse(f.To, out _)) notes.Add($"تا {f.To}");
        return new ReportTable($"گردش ارزی {detail.Code} {detail.Title}", notes,
            [new("date", "تاریخ", ReportColumnKind.Code), new("no", "سند", ReportColumnKind.Code), new("title", "شرح"), new("in", "ارز بدهکار", ReportColumnKind.Number, Sum: false), new("out", "ارز بستانکار", ReportColumnKind.Number, Sum: false),
             new("rate", "نرخ", ReportColumnKind.Number, Sum: false), new("debit", "بدهکار", ReportColumnKind.Amount), new("credit", "بستانکار", ReportColumnKind.Amount), new("fx", "مانده ارزی", ReportColumnKind.Number, Sum: false),
             new("rials", "مانده ریالی", ReportColumnKind.Amount, Sum: false)],
            rows, ChildTitle: "ردیف‌ها");
    }

    private static ReportRow Line(string date, string no, string? title, decimal? debitFx, decimal? creditFx, decimal? rate, decimal debit, decimal credit, decimal fx, decimal rials, List<ReportRow>? children = null) =>
        new(new Dictionary<string, object?>
        {
            ["date"] = date, ["no"] = no, ["title"] = title, ["in"] = debitFx == 0 ? null : debitFx, ["out"] = creditFx == 0 ? null : creditFx, ["rate"] = rate, ["debit"] = debit, ["credit"] = credit, ["fx"] = fx, ["rials"] = rials,
        }, children);
}
