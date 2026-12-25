namespace Erp.Inventory.Contracts;

/// <summary>نوع سند انبار (inv.StockDocs.DocType). رسیدها زیر ۱۰، حواله‌ها از ۱۱.</summary>
public enum StockDocType : byte
{
    /// <summary>موجودی اول دوره.</summary>
    Opening = 1,
    /// <summary>رسید خرید (قبل از فاکتور خرید).</summary>
    PurchaseReceipt = 2,
    /// <summary>رسید برگشت از فروش (از ردیف حواله فروش).</summary>
    SalesReturnReceipt = 3,
    /// <summary>رسید محصول و ضایعات تولید (فقط از گزارش تولید).</summary>
    ProductionReceipt = 4,
    /// <summary>رسید انتقال بین انبارها (جفت حواله انتقال؛ فقط از فرم انتقال).</summary>
    TransferReceipt = 5,
    /// <summary>رسید اضافی انبارگردانی (فقط با بستن انبارگردانی).</summary>
    CountSurplus = 6,
    /// <summary>حواله فروش (قبل از فاکتور فروش).</summary>
    SalesIssue = 11,
    /// <summary>حواله برگشت از خرید (از ردیف رسید خرید).</summary>
    PurchaseReturnIssue = 12,
    /// <summary>حواله مصرف غیرتولیدی (با عامل و مرکز هزینه).</summary>
    Consumption = 13,
    /// <summary>حواله مصرف تولید (فقط از گزارش تولید).</summary>
    ProductionIssue = 14,
    /// <summary>حواله انتقال بین انبارها (جفت رسید انتقال؛ فقط از فرم انتقال).</summary>
    TransferIssue = 15,
    /// <summary>حواله کسری انبارگردانی (فقط با بستن انبارگردانی).</summary>
    CountShortage = 16,
    /// <summary>حواله تحویل دارایی ثابت (فقط از کارت اموال)؛ سند حسابداری ندارد.</summary>
    AssetIssue = 17
}

/// <summary>
/// نگاشت فقط‌خواندنی ردیف سند انبار با سربرگش برای ماژول‌های خرید و فروش (ToSqlQuery روی inv.StockDocLines).
/// </summary>
public sealed class StockLineRef
{
    public const string Sql = """
        SELECT l.Id, l.DocId, d.DocType, d.DocNo, d.DocDate, d.WarehouseId, w.Title AS WarehouseTitle, d.PartyId,
               l.RowNo, l.ItemId, l.Quantity, l.SourceLineId, l.EnteredPrice, l.Amount AS CostAmount, l.SalesOrderLineId, l.PurchaseOrderLineId, l.PackQuantity, u.Title AS PackUnit,
               (SELECT STRING_AGG(o.LotNo, N'، ') FROM inv.StockLineLots k JOIN inv.Lots o ON o.Id = k.LotId WHERE k.LineId = l.Id) AS LotText
        FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId JOIN inv.Warehouses w ON w.Id = d.WarehouseId LEFT JOIN base.Units u ON u.Id = l.PackUnitId
        """;

    public long Id { get; init; }
    public long DocId { get; init; }
    public StockDocType DocType { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public int WarehouseId { get; init; }
    public string WarehouseTitle { get; init; } = "";
    public int? PartyId { get; init; }
    public short RowNo { get; init; }
    public int ItemId { get; init; }
    public decimal Quantity { get; init; }
    public long? SourceLineId { get; init; }
    public decimal? EnteredPrice { get; init; }
    /// <summary>بهای محاسبه‌شده ردیف (بعد از محاسبه بهای تمام‌شده ماه؛ قبل از آن null).</summary>
    public decimal? CostAmount { get; init; }
    /// <summary>ردیف سفارش فروش (حواله) یا سفارش خرید (رسید) که با این ردیف تحویل شده.</summary>
    public long? SalesOrderLineId { get; init; }
    public long? PurchaseOrderLineId { get; init; }
    public decimal? PackQuantity { get; init; }
    public string? PackUnit { get; init; }
    /// <summary>شماره سری‌های ساخت ردیف.</summary>
    public string? LotText { get; init; }

    /// <summary>مقدار با واحد فرعی، مثل «10 کارتن»؛ null = با واحد اصلی نوشته شده.</summary>
    public string? PackText => PackQuantity is { } q ? $"{q:0.######} {PackUnit}" : null;

    /// <summary>مثل «رسید خرید 000003 ردیف 2».</summary>
    public string Title => $"{DocType.Title()} {DocNo:000000} ردیف {RowNo}";
}

/// <summary>ردیف سند انباری که هنوز فاکتور نشده (برای انتخاب در فاکتور یا برگشت).</summary>
/// <param name="InvoiceLineId">برگشت: ردیف فاکتوری که این برگشت انباری به آن مربوط است.</param>
/// <param name="Price">رسید خرید: فی تقریبی؛ حواله فروش: قیمت فروش کالا؛ برگشت: فی ردیف فاکتور.</param>
public sealed record PendingStockLineDto(long LineId, long DocId, StockDocType DocType, int DocNo, string Date, string Warehouse, short RowNo,
    int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, decimal? Price, long? InvoiceLineId = null)
{
    /// <summary>سفارشی که این ردیف از آن تحویل شده؛ فی و تخفیف (به نسبت مقدار) همان سفارش است.</summary>
    public int? OrderNo { get; init; }
    public long? OrderId { get; init; }
    public decimal Discount { get; init; }
    public string? PackText { get; init; }

    public string Title => $"{DocType.Title()} {DocNo:000000} ردیف {RowNo}";
}

public static class StockDocTypes
{
    public static bool IsReceipt(this StockDocType type) => (byte)type < 10;

    /// <summary>طرف حساب (تأمین‌کننده یا مشتری) دارد.</summary>
    public static bool HasParty(this StockDocType type) =>
        type is StockDocType.PurchaseReceipt or StockDocType.SalesReturnReceipt or StockDocType.SalesIssue or StockDocType.PurchaseReturnIssue;

    /// <summary>برگشت است و به ردیف سند مبدأ ارجاع دارد.</summary>
    /// <summary>سند تولید: فقط از گزارش تولید ساخته و اصلاح می‌شود.</summary>
    public static bool IsProduction(this StockDocType type) => type is StockDocType.ProductionReceipt or StockDocType.ProductionIssue;

    /// <summary>انتقال بین انبارها: فقط از فرم انتقال ساخته و اصلاح می‌شود.</summary>
    public static bool IsTransfer(this StockDocType type) => type is StockDocType.TransferReceipt or StockDocType.TransferIssue;

    /// <summary>اختلاف انبارگردانی: فقط با بستن انبارگردانی ساخته و با باز کردن دوباره‌اش حذف می‌شود.</summary>
    public static bool IsCount(this StockDocType type) => type is StockDocType.CountSurplus or StockDocType.CountShortage;

    /// <summary>سندی که ماژول یا فرم دیگری می‌سازد (تولید، انتقال، انبارگردانی) و از فرم رسید و حواله ساخته نمی‌شود.</summary>
    public static bool IsSourced(this StockDocType type) => type.IsProduction() || type.IsTransfer() || type.IsCount() || type == StockDocType.AssetIssue;

    /// <summary>نام فرمی که سند را ساخته است (StockDocs.SourceModule).</summary>
    public static string SourceForm(string? module) => module switch
    {
        "transfer" => "انتقال بین انبارها",
        "count" => "انبارگردانی",
        "assets" => "کارت اموال",
        _ => "گزارش تولید"
    };

    public static bool IsReturn(this StockDocType type) =>
        type is StockDocType.SalesReturnReceipt or StockDocType.PurchaseReturnIssue;

    /// <summary>نوع سند مبدأ برگشت.</summary>
    public static StockDocType? SourceType(this StockDocType type) => type switch
    {
        StockDocType.SalesReturnReceipt => StockDocType.SalesIssue,
        StockDocType.PurchaseReturnIssue => StockDocType.PurchaseReceipt,
        _ => null
    };

    public static string Title(this StockDocType type) => type switch
    {
        StockDocType.Opening => "موجودی اول دوره",
        StockDocType.PurchaseReceipt => "رسید خرید",
        StockDocType.SalesReturnReceipt => "رسید برگشت از فروش",
        StockDocType.SalesIssue => "حواله فروش",
        StockDocType.PurchaseReturnIssue => "حواله برگشت از خرید",
        StockDocType.Consumption => "حواله مصرف",
        StockDocType.ProductionReceipt => "رسید تولید",
        StockDocType.ProductionIssue => "حواله مصرف تولید",
        StockDocType.TransferReceipt => "رسید انتقال",
        StockDocType.TransferIssue => "حواله انتقال",
        StockDocType.CountSurplus => "رسید اضافی انبارگردانی",
        StockDocType.CountShortage => "حواله کسری انبارگردانی",
        StockDocType.AssetIssue => "حواله تحویل دارایی",
        _ => "سند انبار"
    };

    /// <summary>عنوان طرف حساب در فرم.</summary>
    public static string PartyTitle(this StockDocType type) =>
        type is StockDocType.PurchaseReceipt or StockDocType.PurchaseReturnIssue ? "تأمین‌کننده" : "مشتری";
}

/// <summary>رهگیری سری ساخت کالا (inv.Items.LotTracking).</summary>
public enum LotTracking : byte
{
    None = 0,
    Lot = 1,
    /// <summary>سری ساخت با تاریخ انقضای اجباری.</summary>
    LotExpiry = 2
}

public enum LotStatus : byte
{
    Free = 1,
    /// <summary>منتظر تأیید کیفیت؛ فروخته و در تولید مصرف نمی‌شود.</summary>
    Quarantine = 2,
    Blocked = 3
}

/// <summary>سری ساخت یک ردیف. ورود: شماره و تاریخ‌ها (سری تازه خودکار ساخته می‌شود)؛ خروج: سری موجود. مقدار خالی فقط برای تک‌سری = همه ردیف.</summary>
public sealed record LotInput(string? LotNo = null, decimal? Quantity = null, string? ProductionDate = null, string? ExpiryDate = null, int? LotId = null);

/// <summary>سری یک ردیف سند انبار برای نمایش.</summary>
public sealed record LineLotDto(int LotId, string LotNo, decimal Quantity, string? ProductionDate, string? ExpiryDate, LotStatus Status)
{
    public LotInput ToInput() => new(LotNo, Quantity, ProductionDate, ExpiryDate, LotId);
}

/// <summary>ردیف سند انبار تولید.</summary>
/// <param name="Lots">خالی: مصرف از نزدیک‌ترین انقضا.</param>
public sealed record ProductionStockLine(int ItemId, decimal Quantity, string? Description = null, List<LotInput>? Lots = null);

/// <summary>
/// ساخت، اصلاح و حذف سندهای انبار تولید (رسید تولید و حواله مصرف تولید) از ماژول تولید؛ پیاده‌سازی در انبار با همه کنترل‌های
/// سند انبار (موجودی منفی، ماه قفل، نوع کالا). این سندها از فرم‌های انبار اصلاح یا حذف نمی‌شوند.
/// </summary>
public interface IProductionStock
{
    /// <summary>ساخت یا (با existingId) بازنویسی سند؛ شناسه سند.</summary>
    Task<long> SaveAsync(long? existingId, StockDocType type, DateOnly date, int warehouseId, string sourceModule, long sourceId,
        string? description, IReadOnlyList<ProductionStockLine> lines, CancellationToken ct);

    Task DeleteAsync(long docId, CancellationToken ct);

    /// <summary>سری‌های هر کالا در سندهای یک گزارش: (سند، کالا) ← سری‌ها.</summary>
    Task<IReadOnlyDictionary<(long DocId, int ItemId), List<LineLotDto>>> LotsAsync(IReadOnlyCollection<long> docIds, CancellationToken ct);

    /// <summary>شماره سند (برای نمایش).</summary>
    Task<IReadOnlyDictionary<long, int>> NumbersAsync(IReadOnlyCollection<long> docIds, CancellationToken ct);
}

/// <summary>خروج دارایی ثابت از انبار هنگام تحویل؛ پیاده‌سازی در انبار با کنترل موجودی و دوره مالی (بدون مجوز؛ در کارت اموال کنترل می‌شود).</summary>
public interface IAssetStock
{
    Task IssueAsync(int itemId, int warehouseId, DateOnly date, int assetId, string description, CancellationToken ct);

    /// <summary>حذف حواله تحویل این دارایی.</summary>
    Task RemoveAsync(int assetId, CancellationToken ct);
}
