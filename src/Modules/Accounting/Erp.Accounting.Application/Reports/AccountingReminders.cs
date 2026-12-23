using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.FiscalYears;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Reports;

/// <summary>سندهایی که از ماه‌های قبل پیش‌نویس یا موقت مانده‌اند، و پایان سال مالی.</summary>
public class AccountingReminders(IAccountingDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    public const int YearEndDays = 30;
    public const string Vouchers = "acc.vouchers";
    private const string Years = "acc.years";

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(AccountingPermissions.VoucherView)) yield return new(Vouchers, "سندهای پیش‌نویس و موقت ماه‌های قبل");
            if (access.Has(AccountingPermissions.FiscalView)) yield return new(Years, "پایان و بستن سال مالی");
        }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var result = new List<Reminder>();
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        if (access.Has(AccountingPermissions.VoucherView))
        {
            var monthStart = PersianDate.Parse(PersianDate.ToPersian(today)[..8] + "01");
            var years = access.Allowed(ScopeKind.FiscalYear)?.Select(i => (short)i).ToList();
            var userId = access.UserId;
            var rows = db.Vouchers.AsNoTracking()
                .Where(v => v.VoucherDate < monthStart && (v.Status == VoucherStatus.Draft || v.Status == VoucherStatus.Temporary)
                    && db.FiscalYears.Any(y => y.Id == v.FiscalYearId && y.Status == PeriodStatus.Open));
            if (years is not null) rows = rows.Where(v => years.Contains(v.FiscalYearId));
            if (access.OwnDocsOnly) rows = rows.Where(v => v.CreatedBy == userId);
            var counts = await rows.GroupBy(v => v.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            if (counts.FirstOrDefault(c => c.Key == VoucherStatus.Draft) is { } d)
                result.Add(new Reminder(Vouchers, $"{d.Count} سند ماه‌های قبل هنوز پیش‌نویس است و در گزارش‌ها نمی‌آید.", "/vouchers", true));
            if (counts.FirstOrDefault(c => c.Key == VoucherStatus.Temporary) is { } t)
                result.Add(new Reminder(Vouchers, $"{t.Count} سند ماه‌های قبل هنوز موقت است و دائم نشده.",
                    access.Has(AccountingPermissions.VoucherPermanent) ? "/vouchers/numbering" : "/vouchers"));
        }
        if (access.Has(AccountingPermissions.FiscalView))
        {
            var years = await db.FiscalYears.AsNoTracking().OrderBy(y => y.StartDate).Select(y => new { y.Title, y.StartDate, y.EndDate, y.Status }).ToListAsync(ct);
            foreach (var y in years.Where(y => y.EndDate < today && y.Status != PeriodStatus.Closed))
                result.Add(new Reminder(Years, $"سال مالی {y.Title} تمام شده و هنوز بسته نشده است.",
                    access.Has(AccountingPermissions.FiscalClose) ? "/fiscal-years/closing" : "/fiscal-years"));
            if (years.FirstOrDefault(y => y.StartDate <= today && y.EndDate >= today) is { } current && current.EndDate <= today.AddDays(YearEndDays)
                && !years.Any(y => y.StartDate == current.EndDate.AddDays(1)))
                result.Add(new Reminder(Years, $"سال مالی {current.Title} در {PersianDate.ToPersian(current.EndDate)} تمام می‌شود و سال بعد هنوز تعریف نشده است.", "/fiscal-years"));
        }
        return result;
    }
}
