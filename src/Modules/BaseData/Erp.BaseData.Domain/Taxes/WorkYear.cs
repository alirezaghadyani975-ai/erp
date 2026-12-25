using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.BaseData.Domain.Taxes;

/// <summary>یک روز خاص تقویم: تعطیل، یا روز تعطیل هفته‌ای که استثنائاً کاری است.</summary>
public sealed record WorkDaySpec(DateOnly Date, bool IsHoliday, string Title, bool IsTentative = false);

/// <summary>تقویم کاری یک سال شمسی (base.WorkCalendars). تا سالی اینجا تعریف نشده، مدت‌ها در آن سال با روزهای معمولی حساب می‌شوند.</summary>
public class WorkYear : Entity<int>
{
    private readonly List<WorkYearDay> _days = [];

    private WorkYear() { } // EF

    public WorkYear(int persianYear)
    {
        if (persianYear is < 1390 or > 1500) throw new DomainException("سال نامعتبر است.");
        PersianYear = (short)persianYear;
    }

    public short PersianYear { get; private set; }

    /// <summary>جمع ۲ به توان شماره روز هفته.</summary>
    public byte Weekend { get; private set; }

    public IReadOnlyCollection<WorkYearDay> Days => _days;

    public IReadOnlySet<DayOfWeek> WeekendDays => Enum.GetValues<DayOfWeek>().Where(d => (Weekend & (1 << (int)d)) != 0).ToHashSet();

    public void Update(IReadOnlyCollection<DayOfWeek> weekend, IReadOnlyCollection<WorkDaySpec> days)
    {
        if (weekend.Distinct().Count() > 6) throw new DomainException("حداقل یک روز هفته باید کاری باشد.");
        Weekend = (byte)weekend.Distinct().Sum(d => 1 << (int)d);
        foreach (var d in days)
        {
            if (PersianDate.PersianYear(d.Date) != PersianYear) throw new DomainException($"تاریخ {PersianDate.ToPersian(d.Date)} در سال {PersianYear} نیست.");
            if (string.IsNullOrWhiteSpace(d.Title)) throw new DomainException($"عنوان روز {PersianDate.ToPersian(d.Date)} خالی است.");
            if (d.Title.Trim().Length > 150) throw new DomainException($"عنوان روز {PersianDate.ToPersian(d.Date)} حداکثر ۱۵۰ نویسه است.");
        }
        if (days.GroupBy(d => d.Date).FirstOrDefault(g => g.Count() > 1) is { } twin) throw new DomainException($"روز {PersianDate.ToPersian(twin.Key)} دو بار آمده است.");
        // ردیف‌های مانده همان ردیف می‌مانند تا لاگ تغییرات فقط روزهای عوض‌شده را نشان دهد
        _days.RemoveAll(x => days.All(d => d.Date != x.Date));
        foreach (var d in days)
        {
            if (_days.FirstOrDefault(x => x.Date == d.Date) is { } existing) existing.Update(d);
            else _days.Add(new WorkYearDay(d));
        }
    }
}

public class WorkYearDay : Entity<int>
{
    private WorkYearDay() { } // EF

    internal WorkYearDay(WorkDaySpec d)
    {
        Date = d.Date;
        Update(d);
    }

    public int CalendarId { get; private set; }
    public DateOnly Date { get; private set; }
    public bool IsHoliday { get; private set; }
    public string Title { get; private set; } = null!;
    /// <summary>تاریخ قمری محاسبه‌شده که هنوز با تقویم رسمی کنترل نشده است.</summary>
    public bool IsTentative { get; private set; }

    internal void Update(WorkDaySpec d) => (IsHoliday, Title, IsTentative) = (d.IsHoliday, PersianText.Normalize(d.Title), d.IsTentative);
}
