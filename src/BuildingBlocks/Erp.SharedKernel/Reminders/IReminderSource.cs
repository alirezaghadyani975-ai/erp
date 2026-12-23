namespace Erp.SharedKernel.Reminders;

/// <summary>یک موضوع یادآوری (مثلاً «سررسید چک‌های دریافتنی») که کاربر می‌تواند برای خودش خاموش کند.</summary>
/// <param name="Key">کلید ثابت (در ترجیح کاربر ذخیره می‌شود).</param>
public sealed record ReminderKind(string Key, string Title);

/// <summary>یک یادآوری زنده: از خود داده‌ها ساخته می‌شود و با انجام کار خودش می‌رود؛ جایی ذخیره نمی‌شود.</summary>
/// <param name="Text">متن با تعداد و مبلغ. «خوانده‌شده» بودن با همین متن سنجیده می‌شود، پس چیزی که هر روز عوض می‌شود (مثل «۵ روز مانده») در آن نیاید.</param>
/// <param name="Url">صفحه‌ای که کار آنجا انجام می‌شود.</param>
/// <param name="Overdue">وقتش گذشته است.</param>
public sealed record Reminder(string Kind, string Text, string Url, bool Overdue = false);

/// <summary>
/// یادآوری‌های یک ماژول برای کاربر جاری. هر ماژول در DI با AddScoped&lt;IReminderSource, ...&gt; معرفی می‌کند.
/// کاربری که مجوز صفحه مقصد را ندارد موضوع و یادآوری‌اش را نمی‌گیرد (خطای دسترسی داده نمی‌شود) و محدوده داده رعایت می‌شود.
/// </summary>
public interface IReminderSource
{
    IEnumerable<ReminderKind> Kinds { get; }

    Task<List<Reminder>> GetAsync(CancellationToken ct);
}
