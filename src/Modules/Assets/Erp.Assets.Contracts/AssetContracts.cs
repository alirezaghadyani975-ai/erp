namespace Erp.Assets.Contracts;

/// <summary>ردیف دارایی یک فاکتور خرید؛ هر عددش یک کارت اموال می‌شود.</summary>
/// <param name="ReceiptLineId">ردیف رسید خرید؛ کلید پایدار کارت‌ها (ردیف فاکتور با هر اصلاح از نو ساخته می‌شود).</param>
/// <param name="Amount">مبلغ پس از تخفیف و بدون ارزش افزوده همه عددها.</param>
public sealed record AssetPurchaseLine(long ReceiptLineId, int AssetTypeId, string Title, int Quantity, decimal Amount);

public sealed record AssetPurchase(long InvoiceId, int InvoiceDocNo, DateOnly Date, int SupplierId, string? InvoiceNo, IReadOnlyList<AssetPurchaseLine> Lines);

/// <param name="ReceiptLineId">ردیف رسیدی که برگشت خورده.</param>
public sealed record AssetReturnLine(long ReceiptLineId, int Quantity);

/// <summary>
/// کارت‌های اموال از دید ماژول خرید؛ پیاده‌سازی در دارایی ثابت. بدون کنترل مجوز (مجوز در خود فاکتور کنترل شده) و داخل تراکنش فرم.
/// </summary>
public interface IAssetCards
{
    /// <summary>
    /// کارت‌های فاکتور با ردیف‌های فعلی هماهنگ می‌شوند: ساختن، اصلاح بها، حذف کارت ردیف حذف‌شده. کارتی که تحویل شده بها عوض نمی‌کند
    /// و حذف نمی‌شود (خطا).
    /// </summary>
    Task SyncInvoiceAsync(AssetPurchase purchase, CancellationToken ct);

    /// <summary>پیش از حذف فاکتور.</summary>
    Task RemoveInvoiceAsync(long invoiceId, CancellationToken ct);

    /// <summary>برگشت از خرید: به تعداد هر ردیف، کارتِ تحویل‌نشده «برگشت به فروشنده» می‌شود. برگشت قبلی همین فرم اول برداشته می‌شود.</summary>
    Task SyncReturnAsync(long returnId, DateOnly date, IReadOnlyList<AssetReturnLine> lines, CancellationToken ct);

    Task RemoveReturnAsync(long returnId, CancellationToken ct);
}
