using Erp.Api.Components.Shared.Forms;
using Erp.BaseData.Application.Users;

namespace Erp.Api.Components.Shared;

/// <summary>
/// ترجیح‌های ماندگار کاربر در شرکت جاری (base.UserStates): آخرین فیلتر هر گزارش و انتخاب‌های صفحه نخست.
/// خطای خواندن یا نوشتن ترجیح کار کاربر را متوقف نمی‌کند.
/// </summary>
public sealed class UserPrefs(Backend backend)
{
    private sealed class Saved { public string? Range { get; set; } public string Fields { get; set; } = "{}"; }

    /// <summary>برگرداندن گزینه‌های آخرین اجرای گزارش در فیلدهای صفحه.</summary>
    /// <returns>بازه آماده آخرین اجرا، با تاریخ امروز؛ null اگر بازه دلخواه بوده (تاریخ ثابت قدیمی برنمی‌گردد).</returns>
    public async Task<(string From, string To)?> LoadReportAsync(object page, string key, params string[] fields)
    {
        var json = await GetAsync(key);
        if (json is null) return null;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<Saved>(json);
            if (saved is null) return null;
            FieldSnapshot.Restore(page, saved.Fields, fields);
            return DateRanges.Resolve(saved.Range);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public Task SaveReportAsync(object page, string key, string? from, string? to, params string[] fields) =>
        SetAsync(key, System.Text.Json.JsonSerializer.Serialize(new Saved { Range = DateRanges.KeyOf(from, to), Fields = FieldSnapshot.Capture(page, fields) }));

    private const string FilterKey = "/reports/filter";

    private sealed class SavedFilter { public string? Range { get; set; } public bool Temporary { get; set; } = true; public bool NoClosing { get; set; } }

    /// <summary>
    /// فیلتر مشترک گزارش‌های حسابداری: گزینه‌ها و بازه آماده آخرین گزارش. بازه‌ای که بیرون از سال انتخاب‌شده باشد اعمال نمی‌شود.
    /// </summary>
    public async Task LoadFilterAsync(ReportFilterModel filter)
    {
        if (await GetAsync(FilterKey) is not { } json) return;
        SavedFilter? saved;
        try { saved = System.Text.Json.JsonSerializer.Deserialize<SavedFilter>(json); }
        catch (System.Text.Json.JsonException) { return; }
        if (saved is null) return;
        (filter.IncludeTemporary, filter.ExcludeClosing) = (saved.Temporary, saved.NoClosing);
        if (DateRanges.Resolve(saved.Range) is { } r && string.CompareOrdinal(r.From, filter.FromDate) >= 0 && string.CompareOrdinal(r.To, filter.ToDate) <= 0)
            (filter.FromDate, filter.ToDate) = r;
    }

    public Task SaveFilterAsync(ReportFilterModel filter) =>
        SetAsync(FilterKey, System.Text.Json.JsonSerializer.Serialize(new SavedFilter
        {
            Range = DateRanges.KeyOf(filter.FromDate, filter.ToDate), Temporary = filter.IncludeTemporary, NoClosing = filter.ExcludeClosing
        }));

    public async Task<string?> GetAsync(string key) =>
        (await backend.Run<UserStateService, UserStateDto?>(s => s.GetAsync(UserStateKind.Preference, key, default))).Value?.Payload;

    /// <param name="json">شیء یا آرایه JSON؛ دیتابیس مقدار ساده (مثل true) را نمی‌پذیرد.</param>
    public Task SetAsync(string key, string json) =>
        backend.Run<UserStateService>(s => s.SaveAsync(UserStateKind.Preference, key, null, json, default));
}
