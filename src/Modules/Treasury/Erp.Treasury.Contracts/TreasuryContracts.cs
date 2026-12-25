namespace Erp.Treasury.Contracts;

/// <summary>فاکتوری که با دریافت یا پرداخت تسویه می‌شود (trs.InvoiceSettlements.InvoiceKind).</summary>
public enum InvoiceKind : byte
{
    Sales = 1,
    Purchase = 2,
    Expense = 3,
    /// <summary>خرید نسیه یا مخارج بعدی دارایی ثابت (ast.AssetDocs).</summary>
    AssetPurchase = 4,
    /// <summary>فروش دارایی ثابت (ast.AssetDocs)؛ با دریافت تسویه می‌شود.</summary>
    AssetSale = 5,
    /// <summary>هزینه ریالی پرونده خرید خارجی (pur.ImportCosts).</summary>
    ImportCost = 6
}

/// <summary>
/// تسویه فاکتورها از دید ماژول‌های فروش، خرید و هزینه‌ها؛ پیاده‌سازی در خزانه‌داری. فاکتور با اصلاح، برگشت یا حذف قفل نمی‌شود:
/// تسویه‌ای که دیگر جا نمی‌شود آزاد می‌شود و آن دریافت یا پرداخت دوباره «تسویه‌نشده» می‌ماند. همه داخل تراکنش خود فرم.
/// </summary>
public interface IInvoiceSettlements
{
    /// <summary>بعد از اصلاح فاکتور یا ثبت، اصلاح و حذف برگشتش: تسویه بیشتر از مانده (از آخرین) برداشته می‌شود.</summary>
    Task FitAsync(InvoiceKind kind, long invoiceId, CancellationToken ct);

    /// <summary>پیش از حذف فاکتور: همه تسویه‌هایش برداشته می‌شود.</summary>
    Task RemoveAsync(InvoiceKind kind, long invoiceId, CancellationToken ct);

    /// <summary>مبلغ قابل تسویه (پس از برگشت) و تسویه‌شده هر فاکتور.</summary>
    Task<IReadOnlyDictionary<long, InvoiceSettlementStatus>> StatusAsync(InvoiceKind kind, IReadOnlyCollection<long> invoiceIds, CancellationToken ct);
}

/// <param name="Due">مبلغ فاکتور منهای برگشت‌ها.</param>
public sealed record InvoiceSettlementStatus(decimal Due, decimal Settled)
{
    public decimal Remaining => Due - Settled;
}
