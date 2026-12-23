using Erp.SharedKernel.Domain;

namespace Erp.SharedKernel.Abstractions;

/// <summary>
/// کاری که مجاز است ولی کاربر باید آگاهانه تأییدش کند (منفی شدن صندوق، رد شدن از سقف اعتبار). رابط کاربری پیام را می‌پرسد و
/// با «بله» همان عملیات را با تأیید همین کلید دوباره اجرا می‌کند (Backend.Run)؛ پس از هر سرویسی و بدون تغییر صفحه کار می‌کند.
/// </summary>
public sealed class ConfirmationRequiredException(string key, string message) : DomainException(message)
{
    public string Key { get; } = key;
}

/// <summary>تأییدهای همین عملیات. بیرون از رابط کاربری (API، کار زمان‌بندی، تست) کسی برای پرسیدن نیست و هشدار جلوی کار را نمی‌گیرد.</summary>
public sealed class Confirmations
{
    private readonly HashSet<string> _accepted = [];

    /// <summary>کاربری پشت صفحه است که می‌شود از او پرسید.</summary>
    public bool Interactive { get; set; }

    public void Accept(string key) => _accepted.Add(key);

    /// <summary>اگر کاربر هنوز تأیید نکرده باشد، عملیات متوقف (و تراکنش برگردانده) می‌شود تا از او پرسیده شود.</summary>
    public void Demand(string key, string message)
    {
        if (Interactive && !_accepted.Contains(key)) throw new ConfirmationRequiredException(key, message);
    }
}
