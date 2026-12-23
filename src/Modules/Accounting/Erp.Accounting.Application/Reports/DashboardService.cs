using Erp.SharedKernel.Security;
using System.Globalization;
using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Calendar;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Reports;

/// <summary>یک کارت خلاصه صفحه نخست. Url برای رفتن به گزارش مربوط.</summary>
public sealed record KpiDto(string Key, string Title, decimal Amount, string Hint, string? Url);

/// <summary>یک ماه از روند صفحه نخست؛ Cash مانده نقد و بانک در پایان ماه.</summary>
public sealed record TrendMonthDto(string Title, decimal Revenue, decimal Expense, decimal Cash);

public sealed record DashboardDto(
    string Today, short? FiscalYearId, string? FiscalYearTitle, string MonthTitle,
    int DraftCount, int TemporaryCount, List<KpiDto> Kpis, List<VoucherSummaryDto> RecentVouchers, List<TrendMonthDto> Trend);

/// <summary>
/// داده‌های صفحه نخست از سندهای موقت و دائم سال مالی جاری. کارت‌ها بر پایه کد کل‌ها و گروه‌های کدینگ استاندارد
/// (اسکریپت ۰۹) تعریف شده‌اند؛ کد معین با کد کلش شروع می‌شود.
/// </summary>
public class DashboardService(IAccountingDbContext db, TimeProvider clock, IAccessControl access)
{
    private sealed record Kpi(string Key, string Title, string[] Prefixes, bool CreditPositive, bool ThisMonth, string Hint, string? Url);

    private static readonly Kpi[] Kpis =
    [
        new("cash", "موجودی نقد و بانک", ["28"], false, false, "کل ۲۸", "/reports/trial-balance"),
        new("receivable", "دریافتنی‌های تجاری", ["24"], false, false, "کل ۲۴", "/reports/trial-balance"),
        new("payable", "حساب‌ها و اسناد پرداختنی", ["50", "51"], true, false, "کل ۵۰ و ۵۱", "/reports/trial-balance"),
        new("revenue", "درآمد این ماه", ["6"], true, true, "گروه ۶", "/reports/trial-balance"),
        new("expense", "هزینه و بهای تمام‌شده این ماه", ["7", "8"], false, true, "گروه ۷ و ۸", "/reports/trial-balance"),
    ];

    private static readonly string[] MonthNames =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];

    public async Task<DashboardDto> GetAsync(CancellationToken ct)
    {
        access.Demand(AccountingPermissions.Dashboard);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var calendar = new PersianCalendar();
        var dt = today.ToDateTime(TimeOnly.MinValue);
        var (year, month) = (calendar.GetYear(dt), calendar.GetMonth(dt));
        var monthStart = PersianDate.FromPersian(year, month, 1);
        var monthEnd = PersianDate.FromPersian(year, month, calendar.GetDaysInMonth(year, month));

        var fiscalYear = await db.FiscalYears.AsNoTracking()
                             .Where(f => f.StartDate <= today && f.EndDate >= today).Select(f => new { f.Id, f.Title }).FirstOrDefaultAsync(ct)
                         ?? await db.FiscalYears.AsNoTracking().OrderByDescending(f => f.StartDate).Select(f => new { f.Id, f.Title }).FirstOrDefaultAsync(ct);

        var kpis = new List<KpiDto>();
        int drafts = 0, temporaries = 0;
        var recent = new List<VoucherSummaryDto>();
        var trend = new List<TrendMonthDto>();

        if (fiscalYear is not null)
        {
            var counts = await db.Vouchers.AsNoTracking().Where(v => v.FiscalYearId == fiscalYear.Id)
                .GroupBy(v => v.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
            drafts = counts.FirstOrDefault(c => c.Status == VoucherStatus.Draft)?.Count ?? 0;
            temporaries = counts.FirstOrDefault(c => c.Status == VoucherStatus.Temporary)?.Count ?? 0;

            var posted = from l in db.VoucherLines.AsNoTracking()
                         join v in db.Vouchers on l.VoucherId equals v.Id
                         join a in db.Accounts on l.AccountId equals a.Id
                         where v.FiscalYearId == fiscalYear.Id
                               && (v.Status == VoucherStatus.Temporary || v.Status == VoucherStatus.Permanent)
                         select new { a.Code, v.VoucherDate, v.Type, l.Debit, l.Credit };

            foreach (var k in Kpis)
            {
                var (p0, p1) = (k.Prefixes[0], k.Prefixes.Length > 1 ? k.Prefixes[1] : k.Prefixes[0]);
                var q = posted.Where(x => x.Code.StartsWith(p0) || x.Code.StartsWith(p1));
                if (k.ThisMonth)
                    q = q.Where(x => x.VoucherDate >= monthStart && x.VoucherDate <= monthEnd
                                     && x.Type != VoucherType.ClosingTemporary && x.Type != VoucherType.Closing);
                var balance = await q.SumAsync(x => (decimal?)(x.Debit - x.Credit), ct) ?? 0;
                kpis.Add(new KpiDto(k.Key, k.Title, k.CreditPositive ? -balance : balance, k.Hint, k.Url));
            }

            trend = await TrendAsync(fiscalYear.Id, year, month, ct);

            var rows = await db.Vouchers.AsNoTracking().Where(v => v.FiscalYearId == fiscalYear.Id)
                .OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id).Take(8)
                .Select(v => new { v.Id, v.TempNo, v.VoucherNo, v.VoucherDate, v.Description, v.Type, v.Status,
                    Total = v.Lines.Sum(l => l.Debit), v.SourceDocType })
                .ToListAsync(ct);
            recent = rows.Select(r => new VoucherSummaryDto(r.Id, r.TempNo, r.VoucherNo, PersianDate.ToPersian(r.VoucherDate),
                r.Description, r.Type, r.Status, r.Total, r.SourceDocType)).ToList();
        }

        return new DashboardDto(PersianDate.ToPersian(today), fiscalYear?.Id, fiscalYear?.Title,
            $"{MonthNames[month - 1]} {year}", drafts, temporaries, kpis, recent, trend);
    }

    /// <summary>
    /// دوازده ماه تا ماه جاری (از اولین ماه دارای سند) با همان تعریف شاخص‌ها. مانده نقد از مانده سال مالی جاری
    /// به عقب حساب می‌شود (بدون سندهای افتتاحیه و بستن) تا در مرز دو سال مالی هم پیوسته بماند.
    /// </summary>
    private async Task<List<TrendMonthDto>> TrendAsync(short fiscalYearId, int year, int month, CancellationToken ct)
    {
        const int count = 12;
        (int Year, int Month) At(int back) { var i = year * 12 + month - 1 - back; return (i / 12, i % 12 + 1); }
        var start = PersianDate.FromPersian(At(count - 1).Year, At(count - 1).Month, 1);
        var end = PersianDate.FromPersian(year, month, PersianDate.DaysInMonth(year, month));

        var posted = from l in db.VoucherLines.AsNoTracking()
                     join v in db.Vouchers on l.VoucherId equals v.Id
                     join a in db.Accounts on l.AccountId equals a.Id
                     where (v.Status == VoucherStatus.Temporary || v.Status == VoucherStatus.Permanent)
                           && (a.Code.StartsWith("28") || a.Code.StartsWith("6") || a.Code.StartsWith("7") || a.Code.StartsWith("8"))
                     select new { Kind = a.Code.Substring(0, 1), v.FiscalYearId, v.VoucherDate, v.Type, Amount = l.Debit - l.Credit };

        var days = await posted.Where(x => x.VoucherDate >= start && x.VoucherDate <= end && x.Type == VoucherType.Normal)
            .GroupBy(x => new { x.Kind, x.VoucherDate }).Select(g => new { g.Key.Kind, g.Key.VoucherDate, Amount = g.Sum(x => x.Amount) }).ToListAsync(ct);
        if (days.Count == 0) return [];
        var cash = await posted.Where(x => x.Kind == "2" && x.FiscalYearId == fiscalYearId && x.VoucherDate <= end
                                           && x.Type != VoucherType.Closing).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;

        var first = days.Min(d => d.VoucherDate);
        var result = new List<TrendMonthDto>();
        for (var back = 0; back < count; back++)
        {
            var (y, m) = At(back);
            var (from, to) = (PersianDate.FromPersian(y, m, 1), PersianDate.FromPersian(y, m, PersianDate.DaysInMonth(y, m)));
            if (to < first) break;
            var rows = days.Where(d => d.VoucherDate >= from && d.VoucherDate <= to).ToList();
            decimal Sum(params string[] kinds) => rows.Where(r => kinds.Contains(r.Kind)).Sum(r => r.Amount);
            result.Add(new TrendMonthDto($"{MonthNames[m - 1]} {y}", -Sum("6"), Sum("7", "8"), cash));
            cash -= Sum("2");
        }
        result.Reverse();
        return result;
    }
}
