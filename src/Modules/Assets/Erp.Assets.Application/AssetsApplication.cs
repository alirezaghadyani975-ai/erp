using Erp.Assets.Domain;
using Erp.Costing.Contracts;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Assets.Application;

public interface IAssetsDbContext
{
    IQueryable<AssetGroup> Groups { get; }
    IQueryable<SmallAssetLimit> Limits { get; }
    IQueryable<Asset> Assets { get; }
    IQueryable<AssetDoc> Docs { get; }
    IQueryable<DepreciationRun> Runs { get; }

    /// <summary>فقط‌خواندنی: ردیف رسید انبار و شماره فاکتور خرید کارت‌های خریداری‌شده.</summary>
    IQueryable<ReceiptLineRef> ReceiptLines { get; }
    IQueryable<PurchaseInvoiceRef> PurchaseInvoices { get; }

    /// <summary>فقط‌خواندنی از حسابداری: معین‌ها (سطح ۳) و دوره‌های مالی.</summary>
    IQueryable<AccountRef> Accounts { get; }
    IQueryable<PeriodRef> Periods { get; }

    /// <summary>فقط‌خواندنی از بهای تمام‌شده: عوامل و مراکز هزینه.</summary>
    IQueryable<FactorRef> Factors { get; }
    IQueryable<CenterRef> Centers { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: اشخاص و محل‌های استقرار (جدول پایه asset_location).</summary>
    IQueryable<PersonRef> Persons { get; }
    IQueryable<LocationRef> Locations { get; }

    /// <summary>مانده (بدهکار − بستانکار) معین‌ها تا تاریخ از سندهای موقت و دائم.</summary>
    Task<Dictionary<int, decimal>> LedgerBalancesAsync(IReadOnlyCollection<int> accountIds, DateOnly toDate, CancellationToken ct);

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

public sealed class ReceiptLineRef
{
    public long Id { get; init; }
    public int ItemId { get; init; }
    public int WarehouseId { get; init; }
    public string WarehouseTitle { get; init; } = "";
}

public sealed class PurchaseInvoiceRef
{
    public long Id { get; init; }
    public int DocNo { get; init; }
}

public sealed class AccountRef
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class PeriodRef
{
    public int Id { get; init; }
    public short FiscalYearId { get; init; }
    public byte PeriodNo { get; init; }
    public string Title { get; init; } = "";
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    /// <summary>دوره و سالش هر دو بازند.</summary>
    public bool IsOpen { get; init; }
    public DateOnly YearStart { get; init; }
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

public sealed class PersonRef
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class LocationRef
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
}

public static class AssetPermissions
{
    public const string View = "ast.asset.view";
    public const string Create = "ast.asset.create";
    public const string Edit = "ast.asset.edit";
    public const string Delete = "ast.asset.delete";
    public const string Events = "ast.event.edit";
    public const string Groups = "ast.group.edit";
    public const string DepreciationView = "ast.depreciation.view";
    public const string DepreciationRun = "ast.depreciation.run";
    public const string Reports = "ast.report.view";

    public static IPermissionSource List { get; } = new PermissionList("دارایی ثابت")
        .Crud("ast.asset", "دارایی‌ها")
        .Add("ast.event", "مخارج بعدی، جابه‌جایی، فروش و کنارگذاری", ("edit", "ثبت و حذف"))
        .Add("ast.group", "انواع دارایی", ("edit", "تعریف و اصلاح"))
        .Add("ast.depreciation", "استهلاک ماهانه", ("view", "مشاهده"), ("run", "محاسبه و حذف محاسبه"))
        .Add("ast.report", "گزارش‌های دارایی", ("view", "مشاهده"));
}

/// <summary>سند حسابداری فرم؛ وضعیت: 1 پیش‌نویس، 2 موقت، 3 دائم.</summary>
public sealed record AssetVoucherDto(long VoucherId, int TempNo, int? VoucherNo, byte Status);

/// <param name="AssetCount">نوع دارای دارایی حذف نمی‌شود و معین‌ها و عاملش عوض نمی‌شود.</param>
public sealed record AssetGroupDto(int Id, string Title, int AssetAccountId, string AssetAccount, int? AccumulatedAccountId, string? AccumulatedAccount, int? CostFactorId, string? CostFactor,
    bool IsIntangible, DepreciationMethod Method, int? LifeMonths, decimal? AnnualRate, bool IsActive, int AssetCount, int? ExpenseAccountId = null, string? ExpenseAccount = null, string? RateNote = null);

public sealed record SaveAssetGroupRequest(string Title, int AssetAccountId, int? AccumulatedAccountId, int? CostFactorId, bool IsIntangible, DepreciationMethod Method,
    int? LifeMonths = null, decimal? AnnualRate = null, bool IsActive = true, int? ExpenseAccountId = null, string? RateNote = null);

/// <param name="TradeLimit">نصاب معاملات کوچک سال.</param>
/// <param name="Limit">بهایی که کمتر از آن «زیر حد نصاب» است.</param>
public sealed record SmallAssetLimitDto(short Year, decimal TradeLimit, decimal Percent, decimal Limit);

/// <param name="Accumulated">استهلاک انباشته تا آخرین محاسبه.</param>
public sealed record AssetListItemDto(int Id, string Code, string Title, string Group, string? Center, string? Location, string? Custodian, string AcquiredOn, decimal Cost, decimal Accumulated,
    AssetStatus Status, string? SerialNo)
{
    public decimal Book => Cost - Accumulated;
}

public sealed record AssetDocDto(long Id, int DocNo, AssetDocKind Kind, string Date, AssetFunding? Funding, decimal Amount, decimal VatAmount, int? PersonId, string? Person, string? InvoiceNo,
    int? AddedMonths, string? Center, string? Location, string? Custodian, decimal? OutCost, decimal? OutAccumulated, decimal Gain, string? Description, AssetVoucherDto? Voucher);

public sealed record AssetDepreciationDto(string Period, string EndDate, short Months, decimal Amount, string Center);

public sealed record AssetDto(int Id, string Code, string Title, int GroupId, string Group, DepreciationMethod Method, int? LifeMonths, decimal? AnnualRate, decimal SalvageValue,
    string? ServiceDate, string? OpeningDate, decimal OpeningAccumulated, string? SerialNo, string? Notes, int? CenterId, int? LocationId, int? CustodianId, string? Custodian, AssetStatus Status,
    decimal Cost, decimal Accumulated, AssetDocDto Acquisition, List<AssetDocDto> Events, List<AssetDepreciationDto> Depreciation)
{
    /// <summary>کارت صادرشده از فاکتور خرید (بها و نوعش از فاکتور است).</summary>
    public long? PurchaseInvoiceId { get; init; }
    public int? PurchaseInvoiceNo { get; init; }
    public string? StockWarehouse { get; init; }
    public decimal Book => Cost - Accumulated;
    /// <summary>بعد از اولین استهلاک، مخارج، جابه‌جایی یا خروج، مشخصات مالی و محل اولیه عوض نمی‌شود.</summary>
    public bool FinancialsLocked => PurchaseInvoiceId is not null || Depreciation.Count > 0 || Events.Count > 0;
}

/// <summary>تاریخ‌ها شمسی.</summary>
/// <param name="Code">خالی = شماره پلاک بعدی.</param>
public sealed record SaveAssetRequest(string? Code, string Title, int GroupId, DepreciationMethod Method, int? LifeMonths, decimal? AnnualRate, decimal SalvageValue, string AcquiredOn, string? ServiceDate,
    AssetFunding Funding, decimal Cost, decimal VatAmount = 0, int? SupplierId = null, string? InvoiceNo = null, string? OpeningDate = null, decimal OpeningAccumulated = 0,
    int? CenterId = null, int? LocationId = null, int? CustodianId = null, string? SerialNo = null, string? Notes = null);

public sealed record SaveAssetDocRequest(AssetDocKind Kind, string Date, decimal Amount = 0, decimal VatAmount = 0, AssetFunding? Funding = null, int? PersonId = null, string? InvoiceNo = null,
    int? AddedMonths = null, int? CenterId = null, int? LocationId = null, int? CustodianId = null, string? Description = null);

/// <param name="Amount">null = محاسبه نشده.</param>
/// <param name="CanDelete">آخرین محاسبه است و سندش دائم نشده.</param>
public sealed record DepreciationPeriodDto(int PeriodId, byte PeriodNo, string Title, string StartDate, string EndDate, bool IsOpen, int? RunId, int AssetCount, decimal? Amount, AssetVoucherDto? Voucher,
    bool CanRun, bool CanDelete);

public sealed record DepreciationResultDto(string Period, int AssetCount, decimal Amount, int CatchUp);

public static class DependencyInjection
{
    public static IServiceCollection AddAssetsApplication(this IServiceCollection services)
    {
        services.AddSingleton(AssetPermissions.List);
        services.AddScoped<AssetGroupService>();
        services.AddScoped<AssetService>();
        services.AddScoped<Erp.Assets.Contracts.IAssetCards, AssetCards>();
        services.AddScoped<AssetDeliveryService>();
        services.AddScoped<DepreciationService>();
        services.AddScoped<AssetReportService>();
        services.AddScoped<IReminderSource, AssetReminders>();
        return services;
    }
}
