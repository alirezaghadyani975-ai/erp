using Erp.Costing.Application.Abstractions;
using Erp.Costing.Domain;
using Erp.Database;
using Microsoft.EntityFrameworkCore;

namespace Erp.Costing.Infrastructure.Persistence;

/// <summary>
/// نگاشت به جدول‌های schema cost. ساختار فقط با اسکریپت‌های پوشه database.
/// روی اتصال مشترک شرکت (CompanyConnection) کار می‌کند تا با حسابداری در یک تراکنش باشد.
/// </summary>
public class CostingDbContext : DbContext, ICostingDbContext
{
    public CostingDbContext(DbContextOptions<CostingDbContext> options, CompanyConnection connection) : base(options) =>
        connection.Enlist((tx, ct) => Database.UseTransactionAsync(tx, ct), tx => Database.UseTransaction(tx));

    public IQueryable<CostFactor> CostFactors => Set<CostFactor>();
    public IQueryable<CostCenterType> CostCenterTypes => Set<CostCenterType>();
    public IQueryable<CostCenter> CostCenters => Set<CostCenter>();
    public IQueryable<LookupItemRef> LookupItems => Set<LookupItemRef>();
    public IQueryable<PersonRef> Persons => Set<PersonRef>();
    public IQueryable<LaborRateRun> LaborRateRuns => Set<LaborRateRun>();
    public IQueryable<ServiceBase> ServiceBases => Set<ServiceBase>();
    public IQueryable<AllocationSheet> AllocationSheets => Set<AllocationSheet>();
    public IQueryable<OverheadRate> OverheadRates => Set<OverheadRate>();
    public IQueryable<CostPeriodRef> FiscalPeriods => Set<CostPeriodRef>().AsNoTracking();
    public IQueryable<CostEmployeeRef> Employees => Set<CostEmployeeRef>().AsNoTracking();
    public IQueryable<ProdReportRef> ProdReports => Set<ProdReportRef>().AsNoTracking();
    public IQueryable<ProdOperationRef> ProdOperations => Set<ProdOperationRef>();
    public IQueryable<ProdOperatorRef> ProdOperators => Set<ProdOperatorRef>();
    public IQueryable<ProdScrapRef> ProdScraps => Set<ProdScrapRef>().AsNoTracking();
    public IQueryable<PayAttendanceRef> PayAttendances => Set<PayAttendanceRef>().AsNoTracking();
    public IQueryable<PayAttendanceCenterRef> PayAttendanceCenters => Set<PayAttendanceCenterRef>();
    public IQueryable<PayCostRef> PayCosts => Set<PayCostRef>();
    public IQueryable<PayParamRef> PayParams => Set<PayParamRef>();
    public IQueryable<CenterCostRef> CenterCosts => Set<CenterCostRef>();

    void ICostingDbContext.Add<T>(T entity) => Set<T>().Add(entity);
    void ICostingDbContext.Remove<T>(T entity) => Set<T>().Remove(entity);
    Task<int> ICostingDbContext.SaveChangesAsync(CancellationToken ct) => SaveChangesAsync(ct);

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CostingDbContext).Assembly);
}
