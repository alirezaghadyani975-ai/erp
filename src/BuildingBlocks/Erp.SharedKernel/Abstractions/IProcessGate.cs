namespace Erp.SharedKernel.Abstractions;

/// <summary>
/// اگر شرکت برای یک فرم برنامه فرایندی با «تا تأیید نشود، کار بعدی بسته است» ساخته باشد، کار بعدی (فاکتور از پیش‌فاکتور، دائم کردن سند، ...)
/// پیش از انجام همین را صدا می‌زند. بی‌فرایند هیچ اثری ندارد. پیاده‌سازی در ماژول فرم‌ها و فرایندها.
/// </summary>
public interface IProcessGate
{
    /// <summary>هنوز تأیید نشده = DomainException.</summary>
    Task DemandApprovedAsync(string entity, long id, CancellationToken ct);

    /// <summary>علت بسته بودن؛ null = آزاد. برای کار گروهی که باید از موردهای تأییدنشده رد شود.</summary>
    Task<string?> BlockReasonAsync(string entity, long id, CancellationToken ct);
}
