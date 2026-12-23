using System.Collections;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Erp.Api.Components.Shared.Forms;

/// <summary>
/// تبدیل چند فیلد خصوصی یک صفحه به JSON و برعکس (پیش‌نویس فرم و فیلتر گزارش). نام فیلدها با nameof داده می‌شود
/// تا با تغییر نام، خطای کامپایل بدهد. فیلدی که ساختارش عوض شده و دیگر خوانده نمی‌شود، نادیده گرفته می‌شود.
/// </summary>
public static class FieldSnapshot
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static string Capture(object owner, IEnumerable<string> fields) =>
        JsonSerializer.Serialize(fields.ToDictionary(f => f, f => JsonSerializer.SerializeToElement(Field(owner, f).GetValue(owner), Field(owner, f).FieldType, Json)), Json);

    /// <returns>تعداد فیلدهایی که برگردانده شد.</returns>
    public static int Restore(object owner, string payload, IEnumerable<string> fields)
    {
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(payload, Json) ?? [];
        var restored = 0;
        foreach (var name in fields)
        {
            if (!values.TryGetValue(name, out var value)) continue;
            var field = Field(owner, name);
            try
            {
                var read = value.Deserialize(field.FieldType, Json);
                if (read is null && field.FieldType.IsValueType && Nullable.GetUnderlyingType(field.FieldType) is null) continue;
                field.SetValue(owner, read);
                restored++;
            }
            catch (JsonException) { }
        }
        return restored;
    }

    /// <summary>
    /// خالی کردن فهرست‌ها پیش از بازیابی: ردیف‌ها (و وضعیت داخلی ورودی‌هایشان مثل ارزش افزوده دستی) از نو ساخته شوند.
    /// </summary>
    public static void ClearLists(object owner, IEnumerable<string> fields)
    {
        foreach (var name in fields)
        {
            var field = Field(owner, name);
            if (typeof(IList).IsAssignableFrom(field.FieldType) && field.FieldType.IsGenericType) field.SetValue(owner, Activator.CreateInstance(field.FieldType));
        }
    }

    private static FieldInfo Field(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException($"فیلد {name} در {owner.GetType().Name} نیست.");
}
