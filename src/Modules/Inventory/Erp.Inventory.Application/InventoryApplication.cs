using Erp.Costing.Contracts;
using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Inventory.Application;

public interface IInventoryDbContext
{
    IQueryable<ItemGroup> ItemGroups { get; }
    IQueryable<Item> Items { get; }
    IQueryable<ItemCategory> ItemCategories { get; }

    /// <summary>فقط‌خواندنی از دارایی ثابت: انواع دارایی.</summary>
    IQueryable<AssetTypeRef> AssetTypes { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: واحدهای سنجش.</summary>
    IQueryable<UnitRef> Units { get; }
    IQueryable<MeasureUnit> MeasureUnits { get; }
    /// <summary>فقط‌خواندنی: واحدهایی که در کالا یا فرمی آمده‌اند.</summary>
    IQueryable<UsedUnitRef> UsedUnits { get; }

    /// <summary>فقط‌خواندنی از حسابداری: معین‌ها (سطح ۳).</summary>
    IQueryable<AccountRef> Accounts { get; }

    IQueryable<Warehouse> Warehouses { get; }
    IQueryable<StockDoc> StockDocs { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: اشخاص (تأمین‌کننده، مشتری، انباردار).</summary>
    IQueryable<PartyRef> Parties { get; }

    /// <summary>فقط‌خواندنی از بهای تمام‌شده: عوامل و مراکز هزینه (حواله مصرف).</summary>
    IQueryable<FactorRef> Factors { get; }
    IQueryable<CenterRef> Centers { get; }

    /// <summary>فقط‌خواندنی از حسابداری: سال‌های مالی (تاریخ موجودی اول دوره).</summary>
    IQueryable<FiscalYearRef> FiscalYears { get; }
    IQueryable<FiscalPeriodRef> FiscalPeriods { get; }

    IQueryable<StockCount> StockCounts { get; }

    IQueryable<Lot> Lots { get; }
    /// <summary>فقط‌خواندنی: گردش سری‌ها (inv.vLotMoves)؛ مقدار حواله منفی است.</summary>
    IQueryable<LotMoveRef> LotMoves { get; }
    /// <summary>همه ردیف‌های انبار و انبارگردانی کالا به سری «پیش از رهگیری» می‌روند.</summary>
    Task AttachLegacyLotAsync(int itemId, int lotId, CancellationToken ct);
    Task DetachLegacyLotAsync(int lotId, CancellationToken ct);

    /// <summary>فقط‌خواندنی: مانده ردیف‌های سفارش فروش و سفارش خرید.</summary>
    IQueryable<SalesOrderLineRef> SalesOrderLines { get; }
    IQueryable<PurchaseOrderLineRef> PurchaseOrderLines { get; }
    /// <summary>فقط‌خواندنی: مانده دستورهای تولید باز.</summary>
    IQueryable<IncomingProductionRef> IncomingProduction { get; }

    IQueryable<CostRun> CostRuns { get; }
    IQueryable<CostBalance> CostBalances { get; }
    IQueryable<CostAdjustment> CostAdjustments { get; }

    /// <summary>پایان آخرین ماهی که سند بهای تمام‌شده‌اش دائم شده؛ آن ماه و ماه‌های پیش از آن دیگر محاسبه نمی‌شوند.</summary>
    Task<DateOnly?> CostClosedThroughAsync(CancellationToken ct);

    /// <summary>
    /// رسیدهای خرید ماه‌های بسته که مبلغ فاکتورشان با بهای ثبت‌شده (و تعدیل‌های ماه‌های پیش از این ماه) فرق دارد.
    /// </summary>
    Task<List<LateReceipt>> LateReceiptsAsync(DateOnly closedThrough, DateOnly periodStart, CancellationToken ct);

    /// <summary>مبلغ (پس از تخفیف) ردیف فاکتور خریدی که هر ردیف رسید را فاکتور کرده.</summary>
    Task<Dictionary<long, decimal>> ReceiptInvoiceAmountsAsync(IReadOnlyCollection<long> receiptLineIds, CancellationToken ct);

    /// <summary>نوشتن بهای محاسبه‌شده ردیف‌ها (UnitCost، Amount و عنصر مواد در inv.StockLineCosts).</summary>
    /// <summary>بها و عنصرهای هر ردیف؛ مواد = مبلغ − دستمزد − سربار.</summary>
    Task WriteCostsAsync(IReadOnlyCollection<(long LineId, decimal UnitCost, decimal Amount, decimal Labor, decimal Overhead)> rows, CancellationToken ct);

    /// <summary>اجراهای بعد از تاریخ «نیازمند محاسبه دوباره» می‌شوند.</summary>
    Task MarkStaleAfterAsync(DateOnly date, CancellationToken ct);

    /// <summary>کالا در فاکتور خرید یا فروش یا سند انبار آمده است؟</summary>
    Task<bool> IsItemUsedAsync(int itemId, CancellationToken ct);

    /// <summary>فقط‌خواندنی از حسابداری: مانده (بدهکار − بستانکار) معین‌ها تا تاریخ از سندهای موقت و دائم.</summary>
    Task<Dictionary<int, decimal>> LedgerBalancesAsync(IReadOnlyCollection<int> accountIds, DateOnly toDate, CancellationToken ct);

    /// <summary>فاکتور یا برگشتی که هر ردیف سند انبار در آن آمده (ردیف‌های فاکتورنشده در نتیجه نیستند).</summary>
    Task<Dictionary<long, InvoiceLink>> InvoiceLinksAsync(IReadOnlyCollection<long> stockLineIds, CancellationToken ct);

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

public sealed class IncomingProductionRef
{
    public long OrderId { get; init; }
    public int ItemId { get; init; }
    public int WarehouseId { get; init; }
    public decimal Remaining { get; init; }
}

public sealed class LotMoveRef
{
    public long LineId { get; init; }
    public int LotId { get; init; }
    public int ItemId { get; init; }
    public string LotNo { get; init; } = "";
    public DateOnly? ExpiryDate { get; init; }
    public LotStatus Status { get; init; }
    public long DocId { get; init; }
    public StockDocType DocType { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public int WarehouseId { get; init; }
    public int? PartyId { get; init; }
    public string? SourceModule { get; init; }
    public long? SourceId { get; init; }
    public decimal Quantity { get; init; }
}

/// <summary>رسید خرید ماه بسته با اختلاف بهای فاکتور.</summary>
public sealed class LateReceipt
{
    public long LineId { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public int ItemId { get; init; }
    public int WarehouseId { get; init; }
    public decimal Quantity { get; init; }
    public decimal Difference { get; init; }
}

public sealed class AssetTypeRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class UsedUnitRef
{
    public short Id { get; init; }
}

public sealed class UnitRef
{
    public short Id { get; init; }
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class AccountRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class PartyRef
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class FactorRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public CostNature Nature { get; init; }
    public bool IsActive { get; init; }
}

public sealed class CenterRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class FiscalYearRef
{
    public short Id { get; init; }
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    /// <summary>1 باز، 2 قفل، 3 بسته (PeriodStatus حسابداری).</summary>
    public byte Status { get; init; }
}

public sealed class FiscalPeriodRef
{
    public int Id { get; init; }
    public short FiscalYearId { get; init; }
    public byte PeriodNo { get; init; }
    public string Title { get; init; } = "";
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    /// <summary>1 باز، 2 قفل، 3 بسته.</summary>
    public byte Status { get; init; }
}

/// <param name="Status">null = محاسبه نشده.</param>
/// <param name="HasDocs">در این ماه سند انبار هست.</param>
public sealed record CostPeriodDto(int PeriodId, byte PeriodNo, string Title, string StartDate, string EndDate, bool HasDocs,
    CostRunStatus? Status, string? RunAt, long? VoucherId, int? VoucherTempNo, byte? VoucherStatus, decimal IssuedAmount, decimal ReceivedAmount);

/// <summary>نتیجه اجرای محاسبه یک ماه.</summary>
/// <param name="Warnings">اطلاعات ناقص که بهایش صفر حساب شد (مثلاً رسید خرید بدون فاکتور).</param>
public sealed record CostRunResultDto(int RunId, int LineCount, decimal IssuedAmount, decimal ReceivedAmount, long? VoucherId, int? VoucherTempNo,
    List<CostWarningDto> Warnings, string PeriodTitle, List<string>? Notes = null);

/// <summary>ردیفی که اطلاعاتش برای محاسبه بها ناقص بود و بهایش صفر لحاظ شد.</summary>
public sealed record CostWarningDto(string Date, StockDocType Type, long DocId, int DocNo, short RowNo, string Item, decimal Quantity, string Problem);

/// <summary>نوع فرمی که ردیف سند انبار را فاکتور کرده است.</summary>
public enum InvoiceLinkKind : byte
{
    PurchaseInvoice = 1,
    PurchaseReturn = 2,
    SalesInvoice = 3,
    SalesReturn = 4
}

public sealed record InvoiceLink(long StockLineId, InvoiceLinkKind Kind, long DocId, int DocNo)
{
    public string Title => Kind switch
    {
        InvoiceLinkKind.PurchaseInvoice => "فاکتور خرید",
        InvoiceLinkKind.PurchaseReturn => "برگشت از خرید",
        InvoiceLinkKind.SalesInvoice => "فاکتور فروش",
        _ => "برگشت از فروش"
    };

    public string Url => Kind switch
    {
        InvoiceLinkKind.PurchaseInvoice => $"/purchases/{DocId}",
        InvoiceLinkKind.PurchaseReturn => $"/purchases/returns/{DocId}",
        InvoiceLinkKind.SalesInvoice => $"/sales/{DocId}",
        _ => $"/sales/returns/{DocId}"
    };
}

public static class InventoryPermissions
{
    public const string ItemView = "inv.item.view";
    public const string ItemCreate = "inv.item.create";
    public const string ItemEdit = "inv.item.edit";
    public const string ItemDelete = "inv.item.delete";
    public const string Groups = "inv.group.edit";
    public const string Warehouses = "inv.warehouse.edit";
    public const string ReceiptView = "inv.receipt.view";
    public const string ReceiptCreate = "inv.receipt.create";
    public const string ReceiptEdit = "inv.receipt.edit";
    public const string ReceiptDelete = "inv.receipt.delete";
    public const string IssueView = "inv.issue.view";
    public const string IssueCreate = "inv.issue.create";
    public const string IssueEdit = "inv.issue.edit";
    public const string IssueDelete = "inv.issue.delete";
    public const string Kardex = "inv.kardex.view";
    /// <summary>خروج کالایی که برای سفارش دیگری رزرو است (با تأیید).</summary>
    public const string OverrideReserve = "inv.reserve.override";
    public const string Costing = "inv.costing.run";
    public const string Reports = "inv.report.view";
    public const string TransferView = "inv.transfer.view";
    public const string TransferCreate = "inv.transfer.create";
    public const string TransferEdit = "inv.transfer.edit";
    public const string TransferDelete = "inv.transfer.delete";

    public const string LotView = "inv.lot.view";
    public const string LotEdit = "inv.lot.edit";
    /// <summary>فروش و مصرف تولید از سری منقضی (با تأیید).</summary>
    public const string UseExpired = "inv.lot.expired";

    public const string CountView = "inv.count.view";
    public const string CountCreate = "inv.count.create";
    public const string CountEdit = "inv.count.edit";
    public const string CountDelete = "inv.count.delete";
    public const string CountClose = "inv.count.close";

    public static IPermissionSource List { get; } = new PermissionList("کالا و انبار")
        .Crud("inv.item", "کالا و خدمات")
        .Add("inv.group", "گروه‌های کالا", ("edit", "تعریف و اصلاح"))
        .Add("inv.warehouse", "انبارها", ("edit", "تعریف و اصلاح"))
        .Crud("inv.receipt", "رسید انبار")
        .Crud("inv.issue", "حواله انبار")
        .Add("inv.kardex", "کاردکس و موجودی", ("view", "مشاهده"))
        .Add("inv.reserve", "موجودی رزروشده", ("override", "خروج کالای رزروشده برای سفارش دیگر"))
        .Add("inv.lot", "سری ساخت و انقضا", ("view", "مشاهده و ردیابی"), ("edit", "اصلاح تاریخ و وضعیت (قرنطینه، مسدود)"), ("expired", "فروش و مصرف سری منقضی"))
        .Add("inv.costing", "محاسبه بهای تمام‌شده", ("run", "اجرا و مشاهده"))
        .Add("inv.report", "گزارش‌های انبار", ("view", "مشاهده"))
        .Crud("inv.transfer", "انتقال بین انبارها")
        .Crud("inv.count", "انبارگردانی")
        .Add("inv.count", "انبارگردانی", ("close", "بستن و ثبت اختلاف، باز کردن دوباره"));

    /// <summary>پیشوند مجوز فرم رسید یا حواله (برای FormToolbar).</summary>
    public static string Prefix(StockDocType type) => type.IsReceipt() ? "inv.receipt" : "inv.issue";
}

/// <param name="DocCount">تعداد سندهای انبار؛ انبار دارای سند حذف نمی‌شود.</param>
public sealed record WarehouseDto(int Id, string Code, string Title, int? KeeperId, string? KeeperName, bool IsActive, string? Notes, int DocCount);

public sealed record SaveWarehouseRequest(string Code, string Title, int? KeeperId = null, string? Notes = null, bool IsActive = true);

/// <param name="Lots">کالای سری‌دار: سری‌های ردیف. خالی در حواله = خودکار از نزدیک‌ترین انقضا.</param>
public sealed record StockLineRequest(int ItemId, decimal Quantity, long? SourceLineId = null, int? CostFactorId = null,
    int? CostCenterId = null, decimal? EnteredPrice = null, string? Description = null, PackInput? Pack = null, long? OrderLineId = null, List<LotInput>? Lots = null);

public sealed record SaveStockDocRequest(StockDocType Type, string Date, int WarehouseId, int? PartyId, string? Description,
    List<StockLineRequest> Lines);

/// <param name="Invoiced">ردیف‌های فاکتورشده از کل ردیف‌ها (فقط برای رسید خرید، حواله فروش و برگشت‌ها).</param>
public sealed record StockDocListItemDto(long Id, StockDocType Type, int DocNo, string Date, int WarehouseId, string Warehouse,
    int? PartyId, string? PartyName, int LineCount, decimal TotalQuantity, int Invoiced, string? Description);

/// <param name="Source">برگشت: «حواله فروش 000003 ردیف 2».</param>
/// <param name="Invoice">فاکتوری که این ردیف را فاکتور کرده (null = فاکتورنشده).</param>
public sealed record StockLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity,
    long? SourceLineId, string? Source, int? CostFactorId, string? CostFactor, int? CostCenterId, string? CostCenter,
    decimal? EnteredPrice, decimal? UnitCost, decimal? Amount, string? Description, InvoiceLink? Invoice, decimal ReturnedQuantity)
{
    public PackInput? Pack { get; init; }
    public string? PackUnit { get; init; }
    /// <summary>ردیف سفارش فروش یا خریدی که با این ردیف تحویل شده.</summary>
    public long? OrderLineId { get; init; }
    public long? OrderId { get; init; }
    public int? OrderNo { get; init; }
    public List<LineLotDto> Lots { get; init; } = [];
}

public sealed record StockDocDto(long Id, StockDocType Type, int DocNo, string Date, int WarehouseId, string Warehouse,
    int? PartyId, string? PartyName, string? Description, List<StockLineDto> Lines)
{
    /// <summary>ماژول سازنده سند (مثلاً production) و شناسه فرم آن؛ چنین سندی فقط از همان فرم تغییر می‌کند.</summary>
    public string? SourceModule { get; init; }
    public long? SourceId { get; init; }

    /// <summary>سندی که ردیف فاکتورشده یا برگشت‌خورده دارد یا از ماژول دیگری ساخته شده اصلاح و حذف نمی‌شود.</summary>
    public string? LockReason => SourceModule is not null
        ? $"این سند را {StockDocTypes.SourceForm(SourceModule)} ساخته است؛ برای اصلاح یا حذف، همان فرم را تغییر دهید."
        : Lines.FirstOrDefault(l => l.Invoice is not null) is { } li
        ? $"ردیف {li.RowNo} این سند در {li.Invoice!.Title} {li.Invoice.DocNo:000000} آمده است؛ برای اصلاح یا حذف، اول آن را از فاکتور بردارید."
        : Lines.FirstOrDefault(l => l.ReturnedQuantity > 0) is { } lr
            ? $"ردیف {lr.RowNo} این سند برگشت خورده است؛ برای اصلاح یا حذف، اول سند برگشت را حذف کنید."
            : null;
}

/// <summary>ردیف مبدأ قابل برگشت (حواله فروش برای رسید برگشت از فروش، رسید خرید برای حواله برگشت از خرید).</summary>
public sealed record ReturnSourceDto(long LineId, long DocId, int DocNo, string Date, int WarehouseId, string Warehouse, short RowNo,
    int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, decimal Returned, decimal Remaining, InvoiceLink Invoice)
{
    /// <summary>سری‌های ردیف مبدأ با مانده قابل برگشت هر کدام.</summary>
    public List<LineLotDto> Lots { get; init; } = [];
}

/// <param name="UnitCost">بها پس از محاسبه ماهانه؛ null = محاسبه‌نشده.</param>
/// <param name="BalanceAmount">مانده ریالی؛ null اگر ردیفی تا اینجا محاسبه‌نشده باشد.</param>
/// <param name="IsAdjustment">تعدیل بهای رسید ماه بسته با فاکتور دیررس (فقط ریالی؛ سند = همان رسید).</param>
public sealed record KardexRowDto(string Date, StockDocType Type, long DocId, int DocNo, string Warehouse, string? PartyName,
    string? Description, decimal In, decimal Out, decimal Balance, decimal? UnitCost = null, decimal? Amount = null, decimal? BalanceAmount = null,
    bool IsAdjustment = false);

public sealed record KardexDto(int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Opening, List<KardexRowDto> Rows,
    decimal TotalIn, decimal TotalOut, decimal Closing, decimal? OpeningAmount = null, decimal? ClosingAmount = null);

public sealed record StockBalanceDto(int ItemId, string ItemCode, string ItemTitle, string GroupTitle, string UnitTitle,
    int WarehouseId, string Warehouse, decimal Quantity)
{
    /// <summary>رزرو سفارش‌های فروش، و در راه از سفارش‌های خرید و دستورهای تولید؛ همیشه وضعیت امروز.</summary>
    public decimal Reserved { get; init; }
    public decimal OnOrder { get; init; }
    /// <summary>سری منقضی، قرنطینه یا مسدود؛ قابل فروش نیست.</summary>
    public decimal Held { get; init; }
    public decimal Available => Quantity - Reserved - Held;
}

/// <param name="SalesAccount">«کد - عنوان» معین فروش.</param>
public sealed record ItemGroupDto(int Id, int? ParentId, string Title, ItemKind Kind,
    int SalesAccountId, string SalesAccount, int SalesReturnAccountId, string SalesReturnAccount,
    int? PurchaseAccountId, string? PurchaseAccount, bool IsActive, int ItemCount, int? CostAccountId = null, string? CostAccount = null);

public sealed record SaveItemGroupRequest(string Title, ItemKind Kind, int SalesAccountId, int SalesReturnAccountId,
    int? PurchaseAccountId, int? ParentId, bool IsActive = true, int? CostAccountId = null);

public sealed record ItemDto(int Id, string Code, string Title, ItemKind Kind, int GroupId, string GroupTitle,
    short UnitId, string UnitTitle, string? TaxItemId, bool VatExempt, string? Barcode, decimal? SalesPrice, bool IsActive, string? Notes,
    byte? CategoryId = null, string? CategoryTitle = null, decimal? MinStock = null, int? AssetTypeId = null, string? AssetTypeTitle = null)
{
    public List<ItemPackDto> Packs { get; init; } = [];
    public LotTracking LotTracking { get; init; }
    public int? ShelfLifeDays { get; init; }
    public int? ExpiryAlertDays { get; init; }
    public bool LotQuarantine { get; init; }
    public int? LeadTimeDays { get; init; }
    public decimal? MinOrderQuantity { get; init; }
    public decimal? OrderMultiple { get; init; }
}

/// <summary>پارامترهای برنامه‌ریزی مواد کالا.</summary>
public sealed record ItemPlanningRequest(int? LeadTimeDays, decimal? MinOrderQuantity, decimal? OrderMultiple);

/// <summary>تنظیم رهگیری سری ساخت کالا.</summary>
public sealed record ItemLotRequest(LotTracking Tracking, int? ShelfLifeDays = null, int? ExpiryAlertDays = null, bool Quarantine = false);

/// <summary>واحد فرعی: هر «کارتن» چند واحد اصلی است.</summary>
public sealed record ItemPackDto(short UnitId, string Title, decimal Factor);

public sealed record ItemPackRequest(short UnitId, decimal Factor);

/// <param name="Code">خالی = کد بعدی خودکار.</param>
/// <param name="Lots">null = رهگیری سری دست نخورد.</param>
/// <param name="Planning">null = دست نخورد.</param>
public sealed record SaveItemRequest(string? Code, string Title, int GroupId, short UnitId, string? TaxItemId = null,
    bool VatExempt = false, string? Barcode = null, decimal? SalesPrice = null, bool IsActive = true, string? Notes = null,
    byte? CategoryId = null, decimal? MinStock = null, int? AssetTypeId = null, List<ItemPackRequest>? Packs = null, ItemLotRequest? Lots = null, ItemPlanningRequest? Planning = null);

public sealed record ItemUnitDto(short Id, string Title);

public static class DependencyInjection
{
    public static IServiceCollection AddInventoryApplication(this IServiceCollection services)
    {
        services.AddSingleton(InventoryPermissions.List);
        services.AddScoped<ItemGroupService>();
        services.AddScoped<ItemService>();
        services.AddScoped<ItemCategoryService>();
        services.AddScoped<IProductionStock, ProductionStock>();
        services.AddScoped<IAssetStock, AssetStock>();
        services.AddScoped<WarehouseService>();
        services.AddScoped<StockDocService>();
        services.AddScoped<StockLots>();
        services.AddScoped<LotService>();
        services.AddScoped<SupplyService>();
        services.AddScoped<MeasureUnitService>();
        services.AddScoped<IItemPacks>(sp => sp.GetRequiredService<SupplyService>());
        services.AddScoped<StockReportService>();
        services.AddScoped<InventoryReportService>();
        services.AddScoped<Erp.SharedKernel.Reminders.IReminderSource, InventoryReminders>();
        services.AddScoped<StockTransferService>();
        services.AddScoped<StockCountService>();
        services.AddScoped<StockCostingService>();
        return services;
    }
}

public sealed record ItemCategoryDto(byte Id, string Title, int? InventoryAccountId, string? InventoryAccount, bool CanPurchase, bool CanSell,
    bool CanConsume, bool CanProductionInput, bool CanProductionOutput, bool IsScrap, int ItemCount);

public sealed record SaveItemCategoryRequest(int? InventoryAccountId, bool CanPurchase, bool CanSell, bool CanConsume, bool CanProductionInput,
    bool CanProductionOutput);
