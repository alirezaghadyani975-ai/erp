using System.Globalization;

namespace Erp.SharedKernel.Calendar;

/// <param name="IsTentative">تاریخ قمری محاسبه‌شده؛ با تقویم رسمی کنترل شود.</param>
public sealed record HolidayInfo(DateOnly Date, string Title, bool IsTentative);

/// <summary>
/// تعطیلات رسمی ایران برای پر کردن اولیه تقویم یک سال. مناسبت‌های شمسی ثابت‌اند. مناسبت‌های قمری ۱۴۰۵ از تقویم رسمی منتشرشده است؛ سال‌های دیگر
/// محاسبه می‌شود و چون شروع ماه قمری به رؤیت هلال بسته است، ممکن است یک روز فرق کند (<see cref="HolidayInfo.IsTentative"/>).
/// </summary>
public static class IranHolidays
{
    private static readonly (int Month, int Day, string Title)[] Solar =
    [
        (1, 1, "عید نوروز"), (1, 2, "عید نوروز"), (1, 3, "عید نوروز"), (1, 4, "عید نوروز"), (1, 12, "روز جمهوری اسلامی"), (1, 13, "روز طبیعت"),
        (3, 14, "رحلت امام خمینی"), (3, 15, "قیام ۱۵ خرداد"), (11, 22, "پیروزی انقلاب اسلامی"), (12, 29, "ملی شدن صنعت نفت"),
    ];

    /// <summary>روز ۳۰ = آخرین روز ماه.</summary>
    private static readonly (int Month, int Day, string Title)[] Lunar =
    [
        (1, 9, "تاسوعا"), (1, 10, "عاشورا"), (2, 20, "اربعین"), (2, 28, "رحلت پیامبر و شهادت امام حسن مجتبی"), (2, 30, "شهادت امام رضا"),
        (3, 8, "شهادت امام حسن عسکری"), (3, 17, "میلاد پیامبر و امام جعفر صادق"), (6, 3, "شهادت حضرت فاطمه"), (7, 13, "ولادت امام علی"), (7, 27, "مبعث پیامبر"),
        (8, 15, "ولادت حضرت قائم"), (9, 21, "شهادت امام علی"), (10, 1, "عید فطر"), (10, 2, "تعطیلی عید فطر"), (10, 25, "شهادت امام جعفر صادق"),
        (12, 10, "عید قربان"), (12, 18, "عید غدیر"),
    ];

    /// <summary>تاریخ‌های منتشرشده در تقویم رسمی. شهادت امام صادق در خبرهای منتشرشده نبود و از عید فطر حساب شده است.</summary>
    private static readonly Dictionary<int, (int Month, int Day, string Title, bool Tentative)[]> Published = new()
    {
        [1405] =
        [
            (1, 1, "عید فطر", false), (1, 2, "تعطیلی عید فطر", false), (1, 25, "شهادت امام جعفر صادق", true), (3, 6, "عید قربان", false), (3, 14, "عید غدیر", false),
            (4, 3, "تاسوعا", false), (4, 4, "عاشورا", false), (5, 13, "اربعین", false), (5, 21, "رحلت پیامبر و شهادت امام حسن مجتبی", false), (5, 22, "شهادت امام رضا", false),
            (5, 30, "شهادت امام حسن عسکری", false), (6, 8, "میلاد پیامبر و امام جعفر صادق", false), (8, 22, "شهادت حضرت فاطمه", false), (10, 2, "ولادت امام علی", false),
            (10, 16, "مبعث پیامبر", false), (11, 4, "ولادت حضرت قائم", false), (12, 9, "شهادت امام علی", false), (12, 19, "عید فطر", false), (12, 20, "تعطیلی عید فطر", false),
        ],
    };

    /// <summary>تعطیلات یک سال شمسی به ترتیب تاریخ؛ دو مناسبت در یک روز یک ردیف می‌شود.</summary>
    public static List<HolidayInfo> Of(int persianYear)
    {
        var all = Solar.Select(s => new HolidayInfo(PersianDate.FromPersian(persianYear, s.Month, s.Day), s.Title, false)).ToList();
        if (Published.TryGetValue(persianYear, out var known)) all.AddRange(known.Select(k => new HolidayInfo(PersianDate.FromPersian(persianYear, k.Month, k.Day), k.Title, k.Tentative)));
        else all.AddRange(Computed(persianYear));
        return all.GroupBy(h => h.Date).OrderBy(g => g.Key).Select(g => new HolidayInfo(g.Key, string.Join("، ", g.Select(h => h.Title).Distinct()), g.All(h => h.IsTentative))).ToList();
    }

    /// <summary>دیرترِ دو تقویم قراردادی (جدولی و ام‌القری): نزدیک‌ترین به تقویم رسمی ایران در سال‌های ۱۴۰۳ تا ۱۴۰۵، با حداکثر یک روز اختلاف.</summary>
    private static IEnumerable<HolidayInfo> Computed(int persianYear)
    {
        // تنظیم HijriCalendar پیش‌فرض از رجیستری ویندوز خوانده می‌شود؛ صفر = بی‌اثر از آن
        System.Globalization.Calendar[] calendars = [new HijriCalendar { HijriAdjustment = 0 }, new UmAlQuraCalendar()];
        var (start, end) = (PersianDate.FromPersian(persianYear, 1, 1), PersianDate.FromPersian(persianYear + 1, 1, 1));
        var first = calendars[0].GetYear(start.ToDateTime(TimeOnly.MinValue)) - 1;
        for (var year = first; year <= first + 3; year++)
            foreach (var (month, day, title) in Lunar)
            {
                var date = calendars.Select(c => DateOnly.FromDateTime(c.ToDateTime(year, month, day == 30 ? c.GetDaysInMonth(year, month) : day, 0, 0, 0, 0))).Max();
                if (date >= start && date < end) yield return new HolidayInfo(date, title, true);
            }
    }
}
