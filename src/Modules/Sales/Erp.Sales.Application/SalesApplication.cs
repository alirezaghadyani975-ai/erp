using Erp.Accounting.Contracts;
using Erp.Inventory.Contracts;
using Erp.Sales.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Sales.Application;

public interface ISalesDbContext
{
    IQueryable<SalesInvoice> SalesInvoices { get; }
    IQueryable<SalesReturn> SalesReturns { get; }
    IQueryable<Quote> Quotes { get; }
    IQueryable<SalesOrder> Orders { get; }

    /// <summary>فقط‌خواندنی: مانده ردیف‌های سفارش (sls.vOrderProgress).</summary>
    IQueryable<SalesOrderLineRef> OrderLines { get; }
    IQueryable<WarehouseRef> Warehouses { get; }
    IQueryable<PackUnitRef> Units { get; }
    IQueryable<PriceList> PriceLists { get; }
    IQueryable<CustomerTerms> CustomerTerms { get; }

    /// <summary>فقط‌خواندنی: بدهی و چک‌های وصول‌نشده هر مشتری.</summary>
    IQueryable<ExposureRef> Exposures { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: اشخاص.</summary>
    IQueryable<CustomerRef> Customers { get; }

    /// <summary>فقط‌خواندنی از کالا: کالا با معین‌های فروش و برگشت گروهش.</summary>
    IQueryable<SalesItemRef> Items { get; }

    /// <summary>فقط‌خواندنی از حسابداری: عنوان حساب تفصیلی (پروژه).</summary>
    IQueryable<DetailRef> Details { get; }

    /// <summary>فقط‌خواندنی از انبار: ردیف‌های رسید و حواله با سربرگشان.</summary>
    IQueryable<StockLineRef> StockLines { get; }

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

public sealed class CustomerRef
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class SalesItemRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public ItemKind Kind { get; init; }
    public bool IsActive { get; init; }
    public bool VatExempt { get; init; }
    public string UnitTitle { get; init; } = "";
    public int SalesAccountId { get; init; }
    public int SalesReturnAccountId { get; init; }
    public decimal? SalesPrice { get; init; }
    /// <summary>نوع کالا اجازه فروش دارد؛ خدمت همیشه.</summary>
    public bool CanSell { get; init; }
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

public sealed class DetailRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public static class SalesPermissions
{
    public const string InvoiceView = "sls.invoice.view";
    public const string InvoiceCreate = "sls.invoice.create";
    public const string InvoiceEdit = "sls.invoice.edit";
    public const string InvoiceDelete = "sls.invoice.delete";
    public const string ReturnView = "sls.return.view";
    public const string ReturnCreate = "sls.return.create";
    public const string ReturnEdit = "sls.return.edit";
    public const string ReturnDelete = "sls.return.delete";
    public const string ReportView = "sls.report.view";
    public const string QuoteView = "sls.quote.view";
    public const string QuoteCreate = "sls.quote.create";
    public const string QuoteEdit = "sls.quote.edit";
    public const string QuoteDelete = "sls.quote.delete";
    public const string OrderView = "sls.order.view";
    public const string OrderCreate = "sls.order.create";
    public const string OrderEdit = "sls.order.edit";
    public const string OrderDelete = "sls.order.delete";
    public const string CustomerView = "sls.customer.view";
    public const string CustomerEdit = "sls.customer.edit";
    public const string PriceListView = "sls.pricelist.view";
    public const string PriceListEdit = "sls.pricelist.edit";

    public static IPermissionSource List { get; } = new PermissionList("فروش")
        .Crud("sls.quote", "پیش‌فاکتور")
        .Crud("sls.order", "سفارش فروش")
        .Crud("sls.invoice", "فاکتور فروش")
        .Crud("sls.return", "برگشت از فروش")
        .Add("sls.customer", "اعتبار مشتریان", ("view", "مشاهده"), ("edit", "تعیین سقف، مهلت و لیست قیمت"))
        .Add("sls.pricelist", "لیست قیمت", ("view", "مشاهده"), ("edit", "تعریف و اصلاح"))
        .Add("sls.report", "گزارش‌های فروش", ("view", "مشاهده"));
}

public sealed record SalesVoucherDto(long VoucherId, int TempNo, int? VoucherNo, byte Status)
{
    public static SalesVoucherDto? Of(PostedVoucher? v) => v is null ? null : new(v.VoucherId, v.TempNo, v.VoucherNo, v.Status);
}

/// <param name="IssueLineId">کالا: ردیف حواله فروش (کالا و مقدار باید همان حواله باشد)؛ خدمت: خالی.</param>
/// <param name="OrderLineId">خدمت: ردیف سفارش فروشی که فاکتور می‌شود (کالا از راه حواله به سفارش وصل است).</param>
/// <param name="Pack">پیش‌فاکتور: مقدار با واحد فرعی.</param>
public sealed record SalesLineRequest(int ItemId, decimal Quantity, decimal UnitPrice, decimal Discount = 0, decimal VatAmount = 0,
    string? Description = null, long? IssueLineId = null, long? OrderLineId = null, PackInput? Pack = null);

/// <param name="ProjectDetailId">تفصیلی پروژه (برای معین‌هایی مثل درآمد خدمات که پروژه می‌خواهند).</param>
/// <param name="DueDate">سررسید پرداخت؛ خالی = بدون سررسید.</param>
/// <param name="QuoteId">پیش‌فاکتوری که این فاکتور از آن صادر شده.</param>
public sealed record SaveSalesInvoiceRequest(string Date, int CustomerId, TaxInvoiceType InvoiceType, SettlementMethod Settlement,
    decimal? CashAmount, int? ProjectDetailId, string? Description, List<SalesLineRequest> Lines, string? DueDate = null, long? QuoteId = null);

public sealed record SalesInvoiceListItemDto(long Id, int DocNo, string Date, int CustomerId, string CustomerName,
    decimal GrossAmount, decimal DiscountAmount, decimal VatAmount, decimal Total, SettlementMethod Settlement, string? Description,
    SalesVoucherDto? Voucher, string? DueDate, decimal Remaining);

public sealed record SalesLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle,
    decimal Quantity, decimal UnitPrice, decimal Discount, decimal Amount, decimal VatAmount, string? Description, decimal ReturnedQuantity,
    long? IssueLineId, string? Issue, long? OrderLineId = null, int? OrderNo = null, long? OrderId = null)
{
    /// <summary>شماره سری‌های ساخت تحویل‌شده.</summary>
    public string? Lots { get; init; }
}

public sealed record SalesInvoiceDto(long Id, int DocNo, string Date, int CustomerId, string CustomerName, TaxInvoiceType InvoiceType,
    SettlementMethod Settlement, decimal? CashAmount, int? ProjectDetailId, string? ProjectTitle, string? Description,
    decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, decimal VatAmount, decimal Total, TaxStatus TaxStatus,
    List<SalesLineDto> Lines, SalesVoucherDto? Voucher, int ReturnCount, string? DueDate, long? QuoteId, int? QuoteNo, decimal Due, decimal Settled);

/// <param name="ReceiptLineId">کالا: ردیف رسید برگشت از فروش (مقدار باید همان رسید باشد)؛ خدمت: خالی.</param>
public sealed record SalesReturnLineRequest(long InvoiceLineId, decimal Quantity, long? ReceiptLineId = null);

public sealed record SaveSalesReturnRequest(string Date, long InvoiceId, string? Description, List<SalesReturnLineRequest> Lines);

public sealed record SalesReturnListItemDto(long Id, int DocNo, string Date, long InvoiceId, int InvoiceDocNo, string CustomerName,
    decimal NetAmount, decimal VatAmount, decimal Total, string? Description, SalesVoucherDto? Voucher);

public sealed record SalesReturnLineDto(long InvoiceLineId, short RowNo, string ItemCode, string ItemTitle, string UnitTitle,
    decimal Quantity, decimal GrossAmount, decimal Discount, decimal Amount, decimal VatAmount, long? ReceiptLineId, string? Receipt);

public sealed record SalesReturnDto(long Id, int DocNo, string Date, long InvoiceId, int InvoiceDocNo, string InvoiceDate,
    int CustomerId, string CustomerName, string? Description, decimal GrossAmount, decimal DiscountAmount, decimal VatAmount, decimal Total,
    List<SalesReturnLineDto> Lines, SalesVoucherDto? Voucher);

public sealed record SalesReturnableLineDto(long InvoiceLineId, short RowNo, string ItemCode, string ItemTitle, string UnitTitle,
    decimal Quantity, decimal UnitPrice, decimal Amount, decimal VatAmount, decimal ReturnedQuantity, decimal Remaining, long? IssueLineId = null);

public static class DependencyInjection
{
    public static IServiceCollection AddSalesApplication(this IServiceCollection services)
    {
        services.AddSingleton(SalesPermissions.List);
        services.AddScoped<SalesInvoiceService>();
        services.AddScoped<SalesReturnService>();
        services.AddScoped<SalesReportService>();
        services.AddScoped<QuoteService>();
        services.AddScoped<SalesOrderService>();
        services.AddScoped<Erp.SharedKernel.Reminders.IReminderSource, SalesOrderReminders>();
        services.AddScoped<PriceListService>();
        services.AddScoped<CustomerTermsService>();
        return services;
    }
}
