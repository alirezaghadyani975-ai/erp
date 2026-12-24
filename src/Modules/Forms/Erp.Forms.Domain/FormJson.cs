using System.Collections;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;
using Erp.SharedKernel.Domain;

namespace Erp.Forms.Domain;

/// <summary>قالب JSON طرح‌ها: فشرده برای دیتابیس، و خوانا (نام به‌جای شماره) برای هوش مصنوعی و انتقال بین شرکت‌ها.</summary>
public static class FormJson
{
    private static JsonSerializerOptions Create(bool readable)
    {
        var o = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, WriteIndented = readable,
            PropertyNameCaseInsensitive = readable, AllowTrailingCommas = readable, ReadCommentHandling = readable ? JsonCommentHandling.Skip : JsonCommentHandling.Disallow,
            // فهرست خالی نوشته نمی‌شود تا اضافه شدن امکان تازه به برنامه، طرح‌های قبلی را «تغییرکرده» نشان ندهد
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipEmpty } },
        };
        if (readable) o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    private static readonly JsonSerializerOptions Stored = Create(false);
    private static readonly JsonSerializerOptions Readable = Create(true);

    private static void SkipEmpty(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object) return;
        foreach (var p in info.Properties.Where(p => p.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(p.PropertyType)))
            p.ShouldSerialize = static (_, value) => value is ICollection { Count: > 0 };
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Stored);

    public static T Read<T>(string json) where T : new() => JsonSerializer.Deserialize<T>(json, Stored) ?? new T();

    public static string Export<T>(T value) => JsonSerializer.Serialize(value, Readable);

    /// <summary>خواندن متنی که کاربر چسبانده (جواب هوش مصنوعی یا خروجی شرکت دیگر)؛ متن دور JSON نادیده گرفته می‌شود.</summary>
    public static T Import<T>(string? text) where T : new()
    {
        var (start, end) = ((text ?? "").IndexOf('{'), (text ?? "").LastIndexOf('}'));
        if (start < 0 || end < start) throw new DomainException("در متن چسبانده‌شده طرحی پیدا نشد؛ همه جواب را از { تا } کپی کنید.");
        try { return JsonSerializer.Deserialize<T>(text![start..(end + 1)], Readable) ?? new T(); }
        catch (JsonException ex) { throw new DomainException($"متن چسبانده‌شده طرح درستی نیست{(ex.Path is { Length: > 1 } p ? $" (بخش {p})" : "")}{(ex.LineNumber is { } l ? $"، سطر {l + 1}" : "")}."); }
        catch (NotSupportedException) { throw new DomainException("متن چسبانده‌شده طرح درستی نیست."); }
    }
}
