using Erp.Costing.Domain;

namespace Erp.Costing.Application.Abstractions;

public interface ICostingDbContext
{
    IQueryable<CostFactor> CostFactors { get; }
    IQueryable<CostCenterType> CostCenterTypes { get; }
    IQueryable<CostCenter> CostCenters { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: اقلام جدول پایه (مبنای تسهیم و جذب).</summary>
    IQueryable<LookupItemRef> LookupItems { get; }

    /// <summary>فقط‌خواندنی از اطلاعات پایه: اشخاص (مسئول مرکز).</summary>
    IQueryable<PersonRef> Persons { get; }

    IQueryable<LaborRateRun> LaborRateRuns { get; }
    IQueryable<ServiceBase> ServiceBases { get; }
    IQueryable<AllocationSheet> AllocationSheets { get; }
    IQueryable<OverheadRate> OverheadRates { get; }

    // ---- فقط‌خواندنی از ماژول‌های دیگر برای نرخ‌ها و جذب ----
    IQueryable<CostPeriodRef> FiscalPeriods { get; }
    IQueryable<CostEmployeeRef> Employees { get; }
    IQueryable<ProdReportRef> ProdReports { get; }
    IQueryable<ProdOperationRef> ProdOperations { get; }
    IQueryable<ProdOperatorRef> ProdOperators { get; }
    IQueryable<ProdScrapRef> ProdScraps { get; }
    IQueryable<PayAttendanceRef> PayAttendances { get; }
    IQueryable<PayAttendanceCenterRef> PayAttendanceCenters { get; }
    IQueryable<PayCostRef> PayCosts { get; }
    IQueryable<PayParamRef> PayParams { get; }
    IQueryable<CenterCostRef> CenterCosts { get; }

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

/// <summary>قلم جدول پایه (base.LookupItems) با کد فهرستش.</summary>
public sealed class LookupItemRef
{
    public int Id { get; init; }
    public string CategoryCode { get; init; } = "";
    public string? Code { get; init; }
    public string Title { get; init; } = "";
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }
}

public sealed class PersonRef
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsActive { get; init; }
}

public static class CostLookupCodes
{
    /// <summary>فهرست «مبنای تسهیم و جذب» در جدول پایه.</summary>
    public const string CostBase = "cost_base";
}

/// <summary>دوره مالی (ماه) از fin.FiscalPeriods.</summary>
public sealed class CostPeriodRef
{
    public int Id { get; init; }
    public short FiscalYearId { get; init; }
    public string Title { get; init; } = "";
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
}

public sealed class CostEmployeeRef
{
    public int Id { get; init; }
    public string PersonnelNo { get; init; } = "";
    public string DisplayName { get; init; } = "";
}

public sealed class ProdReportRef
{
    public long Id { get; init; }
    public int DocNo { get; init; }
    public DateOnly ReportDate { get; init; }
    public int ProductId { get; init; }
    public decimal Quantity { get; init; }
}

public sealed class ProdOperationRef
{
    public long ReportId { get; init; }
    public int CostCenterId { get; init; }
    public decimal ActualManSeconds { get; init; }
    public decimal ActualMachineSeconds { get; init; }
}

public sealed class ProdOperatorRef
{
    public long ReportId { get; init; }
    public int EmployeeId { get; init; }
    public int? CostCenterId { get; init; }
    public decimal Hours { get; init; }
}

public sealed class ProdScrapRef
{
    public long Id { get; init; }
    public long ReportId { get; init; }
    public int ItemId { get; init; }
    public decimal ActualQty { get; init; }
    /// <summary>۱ فقط مواد، ۲ مواد + دستمزد و سربار.</summary>
    public byte ScrapType { get; init; }
}

/// <summary>کارکرد ماهانه حقوق با سال/ماه و وضعیت اجرا.</summary>
public sealed class PayAttendanceRef
{
    public int Id { get; init; }
    public int RunId { get; init; }
    public short Year { get; init; }
    public byte Month { get; init; }
    public byte RunStatus { get; init; }
    public int EmployeeId { get; init; }
    public decimal WorkDays { get; init; }
    public decimal OtHours { get; init; }
    public decimal? PresenceHours { get; init; }
    public int? GroupId { get; init; }
}

public sealed class PayAttendanceCenterRef
{
    public int AttendanceId { get; init; }
    public int CostCenterId { get; init; }
    public decimal Percent { get; init; }
}

/// <summary>هزینه حقوق هر کارمند در هر اجرا: مزایا (بجز پرداخت از محل ذخیره) + سهم کارفرما + ذخیره‌ها.</summary>
public sealed class PayCostRef
{
    public int RunId { get; init; }
    public int EmployeeId { get; init; }
    public decimal Cost { get; init; }
}

/// <summary>پارامتر سال (GroupId = null) یا جایگزین گروه استخدامی.</summary>
public sealed class PayParamRef
{
    public long Id { get; init; }
    public short? Year { get; init; }
    public int? GroupId { get; init; }
    public string Code { get; init; } = "";
    public decimal Value { get; init; }
}

/// <summary>گردش روزانه معین‌های گروه ۸ با تفصیلی مرکز هزینه (سندهای موقت و دائم عادی).</summary>
public sealed class CenterCostRef
{
    public long Id { get; init; }
    public DateOnly VoucherDate { get; init; }
    public int CenterId { get; init; }
    public bool IsPayroll { get; init; }
    public decimal Amount { get; init; }
}
