namespace Erp.Api.Components.Pages.Forms;

/// <summary>صفحه‌های برنامه که دکمه فرم معمولاً باز می‌کند؛ طراح جای {F1} را با فیلد خودش عوض می‌کند.</summary>
public static class AppPages
{
    public const string Custom = "*";

    public static readonly (string Title, string Url)[] All =
    [
        ("پرداخت تازه به یک شخص", "/treasury/payments/new?person={F1}&name={F1:title}"),
        ("دریافت تازه از یک شخص", "/treasury/receipts/new?person={F1}&name={F1:title}"),
        ("فاکتور فروش از پیش‌فاکتور", "/sales/new?quote={F1}"),
        ("پیش‌فاکتور تازه", "/sales/quotes/new"),
        ("سفارش فروش از پیش‌فاکتور", "/sales/orders/new?quote={F1}"),
        ("درخواست خرید تازه", "/purchases/requests/new"),
        ("سفارش خرید از درخواست خرید", "/purchases/orders/new?request={F1}"),
        ("فاکتور خرید تازه", "/purchases/new"),
        ("شناسایی هزینه تازه", "/expenses/new"),
        ("سند حسابداری تازه", "/vouchers/new"),
        ("گزارش شرکت با همین کالا (کد گزارش را از آدرسش بگذارید)", "/r/کد?item={F1}&item_title={F1:title}"),
        ("کاردکس یک کالا", "/inventory/kardex?item={F1}"),
    ];

    public static string? TitleOf(string? url) => url == Custom ? "آدرس دلخواه" : All.FirstOrDefault(p => p.Url == url).Title;
}
