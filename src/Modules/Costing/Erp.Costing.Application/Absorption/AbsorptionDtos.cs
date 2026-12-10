using Erp.Costing.Contracts;

namespace Erp.Costing.Application.Absorption;

public sealed record CostMonthDto(int PeriodId, string Title, string StartDate, string EndDate);

public sealed record LaborPeriodDto(int PeriodId, string Title, string StartDate, string EndDate, bool Computed,
    LaborRateBasis? Basis, string? ComputedAt);

public sealed record LaborRateRowDto(int EmployeeId, string PersonnelNo, string Name, decimal ProductionShare, decimal Cost,
    decimal PayrollHours, decimal? PresenceHours, decimal ProductionHours, decimal? PayrollRate, decimal? PresenceRate, decimal? ProductionRate);

public sealed record LaborRateSheetDto(int PeriodId, string PeriodTitle, LaborRateBasis Basis, string? Notes, string ComputedAt,
    List<LaborRateRowDto> Rows, decimal? AvgPayroll, decimal? AvgPresence, decimal? AvgProduction, List<string> Warnings);

public sealed record CenterOptionDto(int Id, string Title, CostFunction Function, bool IsActive, AbsorptionBasis? Basis);

public sealed record ServiceBaseRowDto(int Id, int CenterId, string CenterTitle, string EffectiveDate, string? BaseTitle,
    int TargetCount, decimal TotalQuantity);

public sealed class ServiceBaseLineModel
{
    public int? TargetCenterId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class SaveServiceBaseRequest
{
    public int? CenterId { get; set; }
    public string? EffectiveDate { get; set; }
    public int? BaseId { get; set; }
    public string? Notes { get; set; }
    public List<ServiceBaseLineModel> Lines { get; set; } = [];
}

public sealed record AllocationSheetRowDto(int Id, string Title, string FromDate, string ToDate, string ComputedAt, List<string> AppliedMonths);

public sealed record AllocationCenterDto(int CenterId, string Title, CostFunction Function, short? AllocationOrder, decimal DirectCost,
    decimal ReceivedCost, decimal AllocatedCost, decimal Remaining, AbsorptionBasis? Basis, decimal? BaseQuantity, decimal? Rate);

public sealed record AllocationFlowDto(int FromCenterId, int ToCenterId, decimal SharePercent, decimal Amount);

public sealed record AllocationSheetDto(int Id, string Title, string FromDate, string ToDate, string ComputedAt, string? Notes,
    List<AllocationCenterDto> Centers, List<AllocationFlowDto> Flows, List<string> AppliedMonths, List<string> Warnings);

public sealed class ComputeAllocationRequest
{
    public string? Title { get; set; }
    public string? FromDate { get; set; }
    public string? ToDate { get; set; }
}

public sealed record OverheadRateRowDto(int PeriodId, string PeriodTitle, int CenterId, string CenterTitle, AbsorptionBasis Basis,
    decimal Rate, int? SheetId, string? SheetTitle);
