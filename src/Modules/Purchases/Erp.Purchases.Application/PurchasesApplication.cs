using Erp.Accounting.Contracts;
using Erp.Inventory.Contracts;
using Erp.Purchases.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Purchases.Application;

public interface IPurchasesDbContext
{
    IQueryable<PurchaseInvoice> PurchaseInvoices { get; }
    IQueryable<PurchaseReturn> PurchaseReturns { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: اشخاص.</summary>
    IQueryable<PartyRef> Parties { get; }

    /// <summary>فقط‌خواندنی از کالا: کالا با معین‌های گروهش.</summary>
    IQueryable<ItemRef> Items { get; }

    /// <summary>فقط‌خواندنی از انبار: ردیف‌های رسید و حواله با سربرگشان.</summary>
    IQueryable<StockLineRef> StockLines { get; }

    IQueryable<PurchaseRequest> Requests { get; }
    IQueryable<PurchaseInquiry> Inquiries { get; }
    IQueryable<PurchaseOrder> Orders { get; }

    /// <summary>فقط‌خواندنی: مانده ردیف‌های درخواست و سفارش خرید، و وضعیت تأمین کالاها.</summary>
    IQueryable<RequestLineRef> RequestLines { get; }
    IQueryable<PurchaseOrderLineRef> OrderLines { get; }
    IQueryable<ItemSupplyRef> Supply { get; }

    IQueryable<ImportFile> ImportFiles { get; }
    IQueryable<ImportCost> ImportCosts { get; }
    IQueryable<ImportCostType> ImportCostTypes { get; }
    /// <summary>فقط‌خواندنی: معین‌ها و معین‌های الگوی سند خرید خارجی.</summary>
    IQueryable<ImportAccountRef> Accounts { get; }
    IQueryable<TemplateAccountRef> TemplateAccounts { get; }

    IQueryable<RequesterRef> Employees { get; }
    IQueryable<CenterTitleRef> Centers { get; }
    IQueryable<WarehouseRef> Warehouses { get; }
    IQueryable<PackUnitRef> Units { get; }

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

public sealed class PartyRef
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class ItemRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public ItemKind Kind { get; init; }
    public bool IsActive { get; init; }
    public bool VatExempt { get; init; }
    public string UnitTitle { get; init; } = "";
    public int? PurchaseAccountId { get; init; }
    /// <summary>کالای «دارایی ثابت»: نوع دارایی (فاکتور برایش کارت اموال صادر می‌کند).</summary>
    public int? AssetTypeId { get; init; }
    /// <summary>نوع کالا اجازه خرید دارد.</summary>
    public bool CanPurchase { get; init; }
}

/// <summary>مانده هر ردیف درخواست خرید (pur.vRequestProgress).</summary>
public sealed class RequestLineRef
{
    public long LineId { get; init; }
    public long RequestId { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public OrderStatus Status { get; init; }
    public DateOnly? NeededBy { get; init; }
    public short RowNo { get; init; }
    public int ItemId { get; init; }
    public decimal Quantity { get; init; }
    public decimal Ordered { get; init; }
    public decimal Remaining { get; init; }
    public string? Description { get; init; }
}

/// <summary>وضعیت تأمین یک کالا در همه انبارها (inv.vItemSupply).</summary>
public sealed class ItemSupplyRef
{
    public int ItemId { get; init; }
    public decimal OnHand { get; init; }
    public decimal Demand { get; init; }
    public decimal OnOrder { get; init; }
    public decimal Requested { get; init; }
    public decimal MinStock { get; init; }
}

/// <summary>کارمند (نام) برای درخواست‌کننده.</summary>
public sealed class RequesterRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    /// <summary>کاربر برنامه‌ای که همین کارمند است.</summary>
    public int? UserId { get; init; }
    /// <summary>ترک کار نکرده است.</summary>
    public bool IsActive { get; init; }
}

public sealed class CenterTitleRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
}

public sealed class ImportAccountRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>سطح اول تفصیلی‌اش گروه «اعتبارات اسنادی» (پرونده خرید خارجی) را می‌پذیرد.</summary>
    public bool AcceptsImportFile { get; init; }
}

public sealed class TemplateAccountRef
{
    public int Id { get; init; }
    public string DocType { get; init; } = "";
    public string LineKey { get; init; } = "";
    public int? AccountId { get; init; }
}

public sealed class WarehouseRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class PackUnitRef
{
    public short Id { get; init; }
    public string Title { get; init; } = "";
}

public static class PurchasePermissions
{
    public const string InvoiceView = "pur.invoice.view";
    public const string InvoiceCreate = "pur.invoice.create";
    public const string InvoiceEdit = "pur.invoice.edit";
    public const string InvoiceDelete = "pur.invoice.delete";
    public const string ReturnView = "pur.return.view";
    public const string ReturnCreate = "pur.return.create";
    public const string ReturnEdit = "pur.return.edit";
    public const string ReturnDelete = "pur.return.delete";
    public const string RequestView = "pur.request.view";
    public const string RequestCreate = "pur.request.create";
    public const string RequestEdit = "pur.request.edit";
    public const string RequestDelete = "pur.request.delete";
    public const string InquiryView = "pur.inquiry.view";
    public const string InquiryCreate = "pur.inquiry.create";
    public const string InquiryEdit = "pur.inquiry.edit";
    public const string InquiryDelete = "pur.inquiry.delete";
    public const string ImportView = "pur.import.view";
    public const string ImportCreate = "pur.import.create";
    public const string ImportEdit = "pur.import.edit";
    public const string ImportDelete = "pur.import.delete";
    public const string OrderView = "pur.order.view";
    public const string OrderCreate = "pur.order.create";
    public const string OrderEdit = "pur.order.edit";
    public const string OrderDelete = "pur.order.delete";
    public const string ReportView = "pur.report.view";

    public static IPermissionSource List { get; } = new PermissionList("خرید")
        .Crud("pur.request", "درخواست خرید")
        .Crud("pur.inquiry", "استعلام قیمت خرید")
        .Crud("pur.order", "سفارش خرید")
        .Crud("pur.import", "خرید خارجی")
        .Crud("pur.invoice", "فاکتور خرید")
        .Crud("pur.return", "برگشت از خرید")
        .Add("pur.report", "گزارش‌های خرید", ("view", "مشاهده"));
}

/// <summary>سند حسابداری فرم؛ وضعیت: 1 پیش‌نویس، 2 موقت، 3 دائم.</summary>
public sealed record PurchaseVoucherDto(long VoucherId, int TempNo, int? VoucherNo, byte Status)
{
    public static PurchaseVoucherDto? Of(PostedVoucher? v) => v is null ? null : new(v.VoucherId, v.TempNo, v.VoucherNo, v.Status);
}

/// <param name="ReceiptLineId">ردیف رسید خرید؛ کالا و مقدار باید همان رسید باشد.</param>
public sealed record PurchaseLineRequest(int ItemId, decimal Quantity, decimal UnitPrice, decimal Discount = 0, decimal VatAmount = 0,
    string? Description = null, long? ReceiptLineId = null);

/// <summary>تاریخ‌ها شمسی، مثل 1405/07/21.</summary>
public sealed record SavePurchaseInvoiceRequest(string Date, int SupplierId, PayableKind PayableKind, string? InvoiceNo,
    string? InvoiceDate, string? SellerTaxId, string? Description, List<PurchaseLineRequest> Lines);

public sealed record PurchaseInvoiceListItemDto(long Id, int DocNo, string Date, int SupplierId, string SupplierName, string? InvoiceNo,
    decimal NetAmount, decimal DiscountAmount, decimal VatAmount, decimal Total, string? Description, PurchaseVoucherDto? Voucher);

public sealed record PurchaseLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle,
    decimal Quantity, decimal UnitPrice, decimal Discount, decimal Amount, decimal VatAmount, string? Description, decimal ReturnedQuantity,
    long? ReceiptLineId, string? Receipt, int? OrderNo = null, long? OrderId = null);

public sealed record PurchaseInvoiceDto(long Id, int DocNo, string Date, int SupplierId, string SupplierName, PayableKind PayableKind,
    string? InvoiceNo, string? InvoiceDate, string? SellerTaxId, string? Description,
    decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, decimal VatAmount, decimal Total,
    List<PurchaseLineDto> Lines, PurchaseVoucherDto? Voucher, int ReturnCount)
{
    /// <summary>از پرونده خرید خارجی ساخته شده و فقط از همان‌جا عوض می‌شود.</summary>
    public long? ImportFileId { get; init; }
    public int? ImportFileNo { get; init; }
}

/// <param name="IssueLineId">ردیف حواله برگشت از خرید؛ مقدار باید همان حواله باشد.</param>
public sealed record ReturnLineRequest(long InvoiceLineId, decimal Quantity, long? IssueLineId = null);

public sealed record SavePurchaseReturnRequest(string Date, long InvoiceId, string? Description, List<ReturnLineRequest> Lines);

public sealed record PurchaseReturnListItemDto(long Id, int DocNo, string Date, long InvoiceId, int InvoiceDocNo, string SupplierName,
    decimal Amount, decimal VatAmount, decimal Total, string? Description, PurchaseVoucherDto? Voucher);

public sealed record PurchaseReturnLineDto(long InvoiceLineId, short RowNo, string ItemCode, string ItemTitle, string UnitTitle,
    decimal Quantity, decimal Amount, decimal VatAmount, long? IssueLineId, string? Issue);

public sealed record PurchaseReturnDto(long Id, int DocNo, string Date, long InvoiceId, int InvoiceDocNo, string InvoiceDate,
    int SupplierId, string SupplierName, string? Description, decimal Amount, decimal VatAmount, decimal Total,
    List<PurchaseReturnLineDto> Lines, PurchaseVoucherDto? Voucher);

/// <summary>ردیف فاکتور با مانده قابل برگشت (مقدار برگشت‌شده در برگشت‌های دیگر کم شده است).</summary>
public sealed record ReturnableLineDto(long InvoiceLineId, short RowNo, string ItemCode, string ItemTitle, string UnitTitle,
    decimal Quantity, decimal UnitPrice, decimal Amount, decimal VatAmount, decimal ReturnedQuantity, decimal Remaining);

public static class DependencyInjection
{
    public static IServiceCollection AddPurchasesApplication(this IServiceCollection services)
    {
        services.AddSingleton(PurchasePermissions.List);
        services.AddScoped<PurchaseInvoiceService>();
        services.AddScoped<PurchaseReturnService>();
        services.AddScoped<PurchaseReportService>();
        services.AddScoped<PurchaseRequestService>();
        services.AddScoped<PurchaseInquiryService>();
        services.AddScoped<PurchaseOrderService>();
        services.AddScoped<ImportFileService>();
        services.AddScoped<ImportCostTypeService>();
        services.AddScoped<Erp.SharedKernel.Reminders.IReminderSource, PurchaseReminders>();
        return services;
    }
}
