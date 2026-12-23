using Erp.SharedKernel.Calendar;

namespace Erp.Api.Components.Shared;

/// <summary>بازه‌های آماده تاریخ شمسی برای فیلترها. کلید در ترجیح کاربر می‌ماند تا هر روز با تاریخ همان روز حساب شود.</summary>
public static class DateRanges
{
    public sealed record Range(string Key, string Title, Func<(int Year, int Month, string Today), (string From, string To)> Resolve);

    public static readonly IReadOnlyList<Range> All =
    [
        new("today", "امروز", t => (t.Today, t.Today)),
        new("month", "این ماه", t => (Day(t.Year, t.Month, 1), t.Today)),
        new("prev-month", "ماه قبل", t => Month(t.Month == 1 ? t.Year - 1 : t.Year, t.Month == 1 ? 12 : t.Month - 1)),
        new("season", "این فصل", t => (Day(t.Year, (t.Month - 1) / 3 * 3 + 1, 1), t.Today)),
        new("year", "از اول سال", t => (Day(t.Year, 1, 1), t.Today)),
        new("prev-year", "سال قبل", t => (Day(t.Year - 1, 1, 1), Month(t.Year - 1, 12).To)),
    ];

    public static (string From, string To)? Resolve(string? key) => All.FirstOrDefault(r => r.Key == key)?.Resolve(Now(Format.Today()));

    /// <summary>بازه آماده‌ای که همین دو تاریخ را می‌دهد؛ null = بازه دلخواه.</summary>
    public static string? KeyOf(string? from, string? to) => KeyOf(from, to, Format.Today());

    public static string? KeyOf(string? from, string? to, string today)
    {
        var now = Now(today);
        return All.FirstOrDefault(r => r.Resolve(now) == (from, to))?.Key;
    }

    public static (int Year, int Month, string Today) Now(string today) => (int.Parse(today[..4]), int.Parse(today.Substring(5, 2)), today);

    private static string Day(int year, int month, int day) => $"{year:0000}/{month:00}/{day:00}";

    private static (string From, string To) Month(int year, int month) => (Day(year, month, 1), Day(year, month, PersianDate.DaysInMonth(year, month)));
}
