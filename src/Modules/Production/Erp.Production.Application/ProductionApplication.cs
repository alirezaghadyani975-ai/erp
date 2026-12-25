using Erp.Inventory.Contracts;
using Erp.Personnel.Contracts;
using Erp.Production.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Production.Application;

public interface IProductionDbContext
{
    IQueryable<Bom> Boms { get; }
    IQueryable<ProductionReport> Reports { get; }

    /// <summary>فقط‌خواندنی: کالاها با قاعده‌های نوع کالا.</summary>
    IQueryable<ProductionItemRef> Items { get; }
    IQueryable<WarehouseRef> Warehouses { get; }
    IQueryable<CenterRef> Centers { get; }
    IQueryable<EmployeeRef> Employees { get; }
    IQueryable<StockDocRef> StockDocs { get; }

    /// <summary>فقط‌خواندنی: بها و عنصرهای ردیف‌های سندهای انبار تولید (بعد از محاسبه بهای تمام‌شده).</summary>
    IQueryable<ProductionCostLineRef> CostLines { get; }

    /// <summary>فقط‌خواندنی: نرخ میانگین دستمزد انتخابی و نرخ سربار مراکز در هر ماه (بهای تمام‌شده).</summary>
    IQueryable<LaborRateRef> LaborRates { get; }
    IQueryable<OverheadRateRef> OverheadRates { get; }

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

public sealed class ProductionItemRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public string Unit { get; init; } = "";
    public byte? CategoryId { get; init; }
    public string? Category { get; init; }
    public bool CanInput { get; init; }
    public bool CanOutput { get; init; }
    public bool IsScrap { get; init; }
    public bool IsActive { get; init; }
    public LotTracking LotTracking { get; init; }
}

public sealed class WarehouseRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class CenterRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
    /// <summary>نوع مرکز با وظیفه «تولیدی»؛ زمان استاندارد و اپراتور فقط روی این مراکز.</summary>
    public bool IsProduction { get; init; }
}

public sealed class StockDocRef
{
    public long Id { get; init; }
    public StockDocType DocType { get; init; }
    public int DocNo { get; init; }
    public int WarehouseId { get; init; }
}

public static class ProductionPermissions
{
    public const string BomView = "prd.bom.view";
    public const string BomCreate = "prd.bom.create";
    public const string BomEdit = "prd.bom.edit";
    public const string BomDelete = "prd.bom.delete";
    public const string ReportView = "prd.report.view";
    public const string ReportCreate = "prd.report.create";
    public const string ReportEdit = "prd.report.edit";
    public const string ReportDelete = "prd.report.delete";
    public const string AnalysisView = "prd.analysis.view";

    public static IPermissionSource List { get; } = new PermissionList("تولید")
        .Crud("prd.bom", "فرمول ساخت")
        .Crud("prd.report", "گزارش تولید")
        .Add("prd.analysis", "گزارش‌های تحلیلی تولید", ("view", "مشاهده"));
}

// ---------------- DTOs ----------------

public sealed record ProductionItemDto(int Id, string Code, string Title, string Unit, string? Category, bool CanInput, bool CanOutput, bool IsScrap, LotTracking LotTracking = LotTracking.None);

public sealed record LookupDto(int Id, string Title);

public sealed record BomListItemDto(int Id, string Code, string Title, int ProductId, string Product, decimal BaseQuantity, string Unit,
    bool IsDefault, bool IsActive, string? ValidFrom, string? ValidTo, int MaterialCount, int ReportCount);

public sealed record BomDto(int Id, string Code, string Title, int ProductId, decimal BaseQuantity, int OutputWarehouseId, int IssueWarehouseId,
    string? ValidFrom, string? ValidTo, bool IsDefault, bool IsActive, string? Notes, List<BomMaterialInput> Materials, List<BomScrapInput> Scraps,
    List<BomOperationInput> Operations, int ReportCount);

public sealed record SaveBomRequest(string Code, string Title, int ProductId, decimal BaseQuantity, int OutputWarehouseId, int IssueWarehouseId,
    string? ValidFrom, string? ValidTo, bool IsDefault, bool IsActive, string? Notes, List<BomMaterialInput> Materials, List<BomScrapInput> Scraps,
    List<BomOperationInput> Operations);

/// <summary>یک گزینه جایگزین ردیف فرمول: یک یا چند ماده با ضریب نسبت به ۱ واحد ماده اصلی.</summary>
public sealed record SubstituteOptionDto(byte OptionNo, List<BomSubstituteInput> Items);

/// <summary>ردیف مواد پیش‌نویس گزارش تولید از روی فرمول.</summary>
public sealed record DraftMaterialDto(int BomMaterialId, int ItemId, int WarehouseId, decimal StandardQty, List<SubstituteOptionDto> Options);

public sealed record ProductionDraftDto(int BomId, int ProductId, decimal Quantity, int OutputWarehouseId, List<DraftMaterialDto> Materials,
    List<ProductionScrapInput> Scraps, List<ProductionOperationInput> Operations);

public sealed record ProductionReportListItemDto(long Id, int DocNo, string Date, int ProductId, string Product, string Bom, decimal Quantity, string Unit,
    int OperatorCount, decimal OperatorHours, string? Description);

public sealed record StockDocLinkDto(long Id, StockDocType Type, int DocNo, string Warehouse);

public sealed record ProductionReportDto(long Id, int DocNo, string Date, int BomId, int ProductId, decimal Quantity, int OutputWarehouseId,
    string? Description, List<ProductionMaterialInput> Materials, List<ProductionScrapInput> Scraps, List<ProductionOperationInput> Operations,
    List<ProductionOperatorInput> Operators, List<StockDocLinkDto> StockDocs)
{
    public List<ProductionLotsDto> Lots { get; init; } = [];
}

/// <summary>سری‌های یک کالای گزارش در یک انبار: مواد مصرفی یا محصول تولیدشده.</summary>
public sealed record ProductionLotsDto(int ItemId, int WarehouseId, bool Output, List<LineLotDto> Lots);

/// <param name="Lots">خالی: مواد از نزدیک‌ترین انقضا، محصول با شماره «T + شماره گزارش».</param>
public sealed record ProductionLotsInput(int ItemId, int WarehouseId, bool Output, List<LotInput> Lots);

public sealed record SaveProductionReportRequest(string Date, int BomId, decimal Quantity, int OutputWarehouseId, string? Description,
    List<ProductionMaterialInput> Materials, List<ProductionScrapInput> Scraps, List<ProductionOperationInput> Operations,
    List<ProductionOperatorInput> Operators, List<ProductionLotsInput>? Lots = null);

public static class DependencyInjection
{
    public static IServiceCollection AddProductionApplication(this IServiceCollection services)
    {
        services.AddSingleton(ProductionPermissions.List);
        services.AddScoped<BomService>();
        services.AddScoped<ProductionReportService>();
        services.AddScoped<ProductionAnalysisService>();
        return services;
    }
}

/// <summary>ردیف سند انبار تولید با بها (null = محاسبه نشده) و سهم دستمزد و سربار.</summary>
public sealed class ProductionCostLineRef
{
    public long Id { get; init; }
    public long ReportId { get; init; }
    public StockDocType DocType { get; init; }
    public int ItemId { get; init; }
    public decimal Quantity { get; init; }
    public decimal? Amount { get; init; }
    public decimal Labor { get; init; }
    public decimal Overhead { get; init; }
}

/// <summary>میانگین نرخ ساعتی دستمزد انتخابی یک ماه.</summary>
public sealed class LaborRateRef
{
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    public decimal? Rate { get; init; }
}

/// <summary>نرخ جذب سربار یک مرکز در یک ماه؛ Basis: ۱ نفر-ساعت، ۲ ماشین-ساعت، ۳ مقدار تولید.</summary>
public sealed class OverheadRateRef
{
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    public int CenterId { get; init; }
    public byte Basis { get; init; }
    public decimal Rate { get; init; }
}
