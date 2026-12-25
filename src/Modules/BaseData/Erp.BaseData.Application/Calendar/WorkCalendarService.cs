using Erp.BaseData.Application.Abstractions;
using Erp.BaseData.Domain.Taxes;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.BaseData.Application.Calendar;

/// <param name="Id">null = برای این سال تقویمی تعریف نشده است.</param>
public sealed record WorkYearDto(int? Id, int PersianYear, List<DayOfWeek> Weekend, List<WorkDaySpec> Days);

public sealed record SaveWorkYearRequest(int PersianYear, List<DayOfWeek> Weekend, List<WorkDaySpec> Days);

/// <summary>تعریف تقویم کاری هر سال: روزهای تعطیل هفته، مناسبت‌ها و تعطیلی‌های خود شرکت.</summary>
public class WorkCalendarService(IBaseDataDbContext db, IAccessControl access)
{
    /// <summary>سال‌هایی که تقویم دارند.</summary>
    public async Task<List<int>> YearsAsync(CancellationToken ct) => await db.WorkYears.AsNoTracking().OrderByDescending(y => y.PersianYear).Select(y => (int)y.PersianYear).ToListAsync(ct);

    public async Task<WorkYearDto> GetAsync(int persianYear, CancellationToken ct)
    {
        var y = await db.WorkYears.AsNoTracking().Include(x => x.Days).FirstOrDefaultAsync(x => x.PersianYear == persianYear, ct);
        return y is null ? new WorkYearDto(null, persianYear, [DayOfWeek.Friday], [])
            : new WorkYearDto(y.Id, persianYear, [.. y.WeekendDays], y.Days.OrderBy(d => d.Date).Select(d => new WorkDaySpec(d.Date, d.IsHoliday, d.Title, d.IsTentative)).ToList());
    }

    public async Task<int> SaveAsync(SaveWorkYearRequest r, CancellationToken ct)
    {
        access.Demand(BaseDataPermissions.Calendar);
        var year = await db.WorkYears.Include(x => x.Days).FirstOrDefaultAsync(x => x.PersianYear == r.PersianYear, ct);
        if (year is null) db.WorkYears.Add(year = new WorkYear(r.PersianYear));
        year.Update(r.Weekend, r.Days);
        await db.SaveChangesAsync(ct);
        return year.Id;
    }

    /// <summary>سال دوباره بی‌تقویم می‌شود و مدت‌ها با روزهای معمولی حساب می‌شوند.</summary>
    public async Task DeleteAsync(int persianYear, CancellationToken ct)
    {
        access.Demand(BaseDataPermissions.Calendar);
        var year = await db.WorkYears.Include(x => x.Days).FirstOrDefaultAsync(x => x.PersianYear == persianYear, ct) ?? throw new NotFoundException($"برای سال {persianYear} تقویمی تعریف نشده است.");
        db.WorkYears.Remove(year);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>تقویم شرکت برای همه ماژول‌ها؛ در هر عملیات یک بار خوانده می‌شود.</summary>
public sealed class WorkCalendarProvider(IBaseDataDbContext db) : IWorkCalendar
{
    private WorkCalendar? _calendar;

    public async Task<WorkCalendar> GetAsync(CancellationToken ct)
    {
        if (_calendar is not null) return _calendar;
        var years = await db.WorkYears.AsNoTracking().Include(y => y.Days).ToListAsync(ct);
        return _calendar = years.Count == 0 ? WorkCalendar.Everyday
            : new WorkCalendar(years.Select(y => new WorkCalendar.Year(y.PersianYear, y.WeekendDays, y.Days.ToDictionary(d => d.Date, d => d.IsHoliday))));
    }
}

/// <summary>شرکتی که امسال تقویم دارد، سال بعد بی‌خبر به روزهای معمولی برنگردد.</summary>
public class CalendarReminders(IBaseDataDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    public IEnumerable<ReminderKind> Kinds => access.Has(BaseDataPermissions.Calendar) ? [new("base.calendar", "تقویم کاری سال بعد")] : [];

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        if (!access.Has(BaseDataPermissions.Calendar)) return [];
        var today = PersianDate.ToPersian(DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime)));
        var (year, month) = (int.Parse(today[..4]), int.Parse(today[5..7]));
        var defined = await db.WorkYears.AsNoTracking().Where(y => y.PersianYear >= year - 1).Select(y => (int)y.PersianYear).ToListAsync(ct);
        if (month >= 11 && defined.Contains(year) && !defined.Contains(year + 1)) return [new("base.calendar", $"تقویم سال {year + 1} هنوز تعریف نشده است؛ تا تعریف نشود، تعطیلات آن سال در مدت‌ها حساب نمی‌شود.", $"/base/calendar?year={year + 1}")];
        if (defined.Contains(year - 1) && !defined.Contains(year)) return [new("base.calendar", $"تقویم سال {year} تعریف نشده است و تعطیلات در مدت‌ها حساب نمی‌شود.", $"/base/calendar?year={year}", true)];
        return [];
    }
}
