using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Erp.Api.Components.Shared;

/// <summary>ستون‌های پنهان یک فهرست یا گزارش (ترجیح کاربر، آرایه JSON). ستون تازه‌ای که بعداً به فهرست اضافه شود دیده می‌شود.</summary>
public static class ColumnPref
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    /// <param name="tab">کلید تب (مسیر صفحه با query).</param>
    /// <param name="kind">نوع گزارش، در صفحه‌ای که چند گزارش دارد.</param>
    public static string Key(string? tab, string? kind = null) => $"/columns/{tab?.Split('?')[0]}{(kind is null ? "" : "/" + kind)}";

    public static IEnumerable<string> Read(string? json)
    {
        try { return json is null ? [] : JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string Write(IEnumerable<string> hidden) => JsonSerializer.Serialize(hidden, Options);
}
