namespace Erp.SharedKernel.Calendar;

/// <summary>تقویم کاری شرکت برای مدت‌ها و مهلت‌ها. سالی که تقویمش تعریف نشده روز تعطیل ندارد و همان روزهای معمولی است.</summary>
public sealed class WorkCalendar
{
    /// <summary>یک سال تعریف‌شده.</summary>
    /// <param name="Weekend">روزهای تعطیل هفته.</param>
    /// <param name="Days">روزهای خاص: true تعطیل، false روز کاری استثنایی.</param>
    public sealed record Year(int PersianYear, IReadOnlySet<DayOfWeek> Weekend, IReadOnlyDictionary<DateOnly, bool> Days);

    /// <summary>بدون تقویم: هر روز کاری است.</summary>
    public static readonly WorkCalendar Everyday = new([]);

    /// <summary>سقف گشتن دنبال روز کاری (جلوی دور بی‌پایان اگر چند سال همه‌اش تعطیل باشد).</summary>
    private const int MaxDays = 6000;

    private readonly Dictionary<int, Year> _years;

    public WorkCalendar(IEnumerable<Year> years) => _years = years.ToDictionary(y => y.PersianYear);

    public bool IsEmpty => _years.Count == 0;

    public bool IsDefined(int persianYear) => _years.ContainsKey(persianYear);

    public bool IsHoliday(DateOnly date) =>
        _years.Count > 0 && _years.TryGetValue(PersianDate.PersianYear(date), out var y) && (y.Days.TryGetValue(date, out var holiday) ? holiday : y.Weekend.Contains(date.DayOfWeek));

    /// <summary>تعداد روز کاری از تا، با خود هر دو روز؛ «تا» پیش از «از» = صفر.</summary>
    public int WorkDays(DateOnly from, DateOnly to)
    {
        if (to < from) return 0;
        var days = to.DayNumber - from.DayNumber + 1;
        if (_years.Count == 0 || days > MaxDays) return days;
        var count = 0;
        for (var d = from; d <= to; d = d.AddDays(1)) if (!IsHoliday(d)) count++;
        return count;
    }

    /// <summary>چند روز کاری بعد (یا با عدد منفی، قبل). صفر = خود همان روز.</summary>
    public DateOnly AddWorkDays(DateOnly date, int days)
    {
        if (_years.Count == 0) return date.AddDays(days);
        var (step, left) = (Math.Sign(days), Math.Abs(days));
        for (var guard = 0; left > 0 && guard < MaxDays; guard++)
        {
            date = date.AddDays(step);
            if (!IsHoliday(date)) left--;
        }
        return date;
    }

    /// <summary>
    /// زمان پایان یک مدت، با کنار گذاشتن روزهای تعطیل: فقط ساعت‌های روزهای کاری می‌گذرد. پس ۲۴ ساعت از چهارشنبه ساعت ۱۰ با پنجشنبه و جمعه
    /// تعطیل، شنبه ساعت ۱۰ است؛ و کاری که روز تعطیل برسد از اول روز کاری بعد حساب می‌شود.
    /// </summary>
    public DateTime AddHoursUtc(DateTime utc, int hours)
    {
        if (_years.Count == 0) return utc.AddHours(hours);
        var at = PersianDate.ToIranTime(utc);
        var left = TimeSpan.FromHours(hours);
        for (var guard = 0; left > TimeSpan.Zero && guard < MaxDays; guard++)
        {
            var next = at.Date.AddDays(1);
            if (!IsHoliday(DateOnly.FromDateTime(at)))
            {
                if (at + left <= next) return ToUtc(at + left);
                left -= next - at;
            }
            at = next;
        }
        return ToUtc(at);

        static DateTime ToUtc(DateTime iran) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(iran, DateTimeKind.Unspecified), PersianDate.IranZone);
    }
}

/// <summary>تقویم کاری شرکت جاری (ماژول اطلاعات پایه پیاده می‌کند).</summary>
public interface IWorkCalendar
{
    Task<WorkCalendar> GetAsync(CancellationToken ct);
}
