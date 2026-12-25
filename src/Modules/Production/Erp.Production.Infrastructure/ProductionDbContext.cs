using Erp.Database;
using Erp.Inventory.Contracts;
using Erp.Personnel.Contracts;
using Erp.Production.Application;
using Erp.Production.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Production.Infrastructure;

/// <summary>نگاشت به جدول‌های schema prd (ساختار فقط با اسکریپت‌های پوشه database).</summary>
public class ProductionDbContext : DbContext, IProductionDbContext
{
    public ProductionDbContext(DbContextOptions<ProductionDbContext> options, CompanyConnection connection) : base(options) =>
        connection.Enlist((tx, ct) => Database.UseTransactionAsync(tx, ct), tx => Database.UseTransaction(tx));

    public IQueryable<Bom> Boms => Set<Bom>();
    public IQueryable<ProductionReport> Reports => Set<ProductionReport>();
    public IQueryable<WorkOrder> WorkOrders => Set<WorkOrder>();
    public IQueryable<CenterCapacity> Capacities => Set<CenterCapacity>();
    public IQueryable<WorkOrderProgressRef> WorkOrderProgress => Set<WorkOrderProgressRef>();
    public IQueryable<WorkOrderNeedRef> WorkOrderNeeds => Set<WorkOrderNeedRef>();
    public IQueryable<UsableStockRef> Stock => Set<UsableStockRef>();
    public IQueryable<ItemSupplyRef> Supply => Set<ItemSupplyRef>();
    public IQueryable<SalesOrderLineRef> SalesLines => Set<SalesOrderLineRef>();
    public IQueryable<PurchaseOrderLineRef> PurchaseLines => Set<PurchaseOrderLineRef>();
    public IQueryable<PurchaseNeedRef> PurchaseRequests => Set<PurchaseNeedRef>();
    public IQueryable<ProductionItemRef> Items => Set<ProductionItemRef>().AsNoTracking();
    public IQueryable<WarehouseRef> Warehouses => Set<WarehouseRef>().AsNoTracking();
    public IQueryable<CenterRef> Centers => Set<CenterRef>().AsNoTracking();
    public IQueryable<EmployeeRef> Employees => Set<EmployeeRef>().AsNoTracking();
    public IQueryable<StockDocRef> StockDocs => Set<StockDocRef>().AsNoTracking();
    public IQueryable<ProductionCostLineRef> CostLines => Set<ProductionCostLineRef>().AsNoTracking();
    public IQueryable<LaborRateRef> LaborRates => Set<LaborRateRef>();
    public IQueryable<OverheadRateRef> OverheadRates => Set<OverheadRateRef>();

    void IProductionDbContext.Add<T>(T entity) => Set<T>().Add(entity);
    void IProductionDbContext.Remove<T>(T entity) => Set<T>().Remove(entity);
    Task<int> IProductionDbContext.SaveChangesAsync(CancellationToken ct) => SaveChangesAsync(ct);

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Bom>(e =>
        {
            e.ToTable("Boms", "prd", t => t.HasTrigger("trg_Boms_Product"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(30);
            e.Property(x => x.Title).HasMaxLength(150);
            e.Property(x => x.BaseQuantity).HasPrecision(18, 6);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasColumnType("datetime2(0)");
            e.HasMany(x => x.Materials).WithOne().HasForeignKey(m => m.BomId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Materials).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.Scraps).WithOne().HasForeignKey(m => m.BomId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Scraps).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.Operations).WithOne().HasForeignKey(m => m.BomId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Operations).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(x => x.DomainEvents);
        });
        b.Entity<BomMaterial>(e =>
        {
            e.ToTable("BomMaterials", "prd", t => t.HasTrigger("trg_BomMaterials_Item"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Quantity).HasPrecision(18, 6);
            e.Property(x => x.LossPercent).HasPrecision(5, 2);
            e.Property(x => x.Notes).HasMaxLength(200);
            e.HasMany(x => x.Substitutes).WithOne().HasForeignKey(s => s.MaterialId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Substitutes).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        b.Entity<BomSubstitute>(e =>
        {
            e.ToTable("BomSubstitutes", "prd");
            e.HasKey(x => x.Id);
            e.Property(x => x.Factor).HasPrecision(18, 6);
        });
        b.Entity<BomScrap>(e =>
        {
            e.ToTable("BomScraps", "prd", t => t.HasTrigger("trg_BomScraps_Item"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Quantity).HasPrecision(18, 6);
        });
        b.Entity<BomOperation>(e =>
        {
            e.ToTable("BomOperations", "prd");
            e.HasKey(x => x.Id);
            e.Property(x => x.ManSeconds).HasPrecision(18, 2);
            e.Property(x => x.MachineSeconds).HasPrecision(18, 2);
            e.Property(x => x.Notes).HasMaxLength(200);
        });

        b.Entity<ProductionReport>(e =>
        {
            e.ToTable("ProductionReports", "prd", t => t.HasTrigger("trg_ProductionReports_WorkOrder"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Quantity).HasPrecision(18, 6);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasColumnType("datetime2(0)");
            e.Property(x => x.UpdatedAt).HasColumnType("datetime2(0)");
            e.HasMany(x => x.Materials).WithOne().HasForeignKey(m => m.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Materials).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.Scraps).WithOne().HasForeignKey(m => m.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Scraps).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.Operations).WithOne().HasForeignKey(m => m.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Operations).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.Operators).WithOne().HasForeignKey(m => m.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Operators).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.StockDocs).WithOne().HasForeignKey(m => m.ReportId).OnDelete(DeleteBehavior.NoAction);
            e.Navigation(x => x.StockDocs).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(x => x.DomainEvents);
        });
        b.Entity<ProductionMaterial>(e =>
        {
            e.ToTable("ProductionMaterials", "prd");
            e.HasKey(x => x.Id);
            e.Property(x => x.StandardQty).HasPrecision(18, 6);
            e.Property(x => x.ActualQty).HasPrecision(18, 6);
        });
        b.Entity<ProductionScrap>(e =>
        {
            e.ToTable("ProductionScraps", "prd");
            e.HasKey(x => x.Id);
            e.Property(x => x.StandardQty).HasPrecision(18, 6);
            e.Property(x => x.ActualQty).HasPrecision(18, 6);
        });
        b.Entity<ProductionOperation>(e =>
        {
            e.ToTable("ProductionOperations", "prd");
            e.HasKey(x => new { x.ReportId, x.CostCenterId });
            e.Property(x => x.StdManSeconds).HasPrecision(18, 2);
            e.Property(x => x.StdMachineSeconds).HasPrecision(18, 2);
            e.Property(x => x.ActualManSeconds).HasPrecision(18, 2);
            e.Property(x => x.ActualMachineSeconds).HasPrecision(18, 2);
        });
        b.Entity<ProductionOperator>(e =>
        {
            e.ToTable("ProductionOperators", "prd");
            e.HasKey(x => new { x.ReportId, x.EmployeeId });
            e.Property(x => x.Hours).HasPrecision(8, 2);
        });
        b.Entity<ProductionStockDoc>(e =>
        {
            e.ToTable("ProductionStockDocs", "prd");
            e.HasKey(x => new { x.ReportId, x.StockDocId });
        });

        b.Entity<ProductionItemRef>(e =>
        {
            e.HasKey(x => x.Id);
            e.ToSqlQuery("""
                SELECT i.Id, i.Code, i.Title, u.Title AS Unit, i.CategoryId, c.Title AS Category, i.IsActive,
                       ISNULL(c.CanProductionInput, CAST(0 AS BIT)) AS CanInput, ISNULL(c.CanProductionOutput, CAST(0 AS BIT)) AS CanOutput,
                       ISNULL(c.IsScrap, CAST(0 AS BIT)) AS IsScrap, i.LotTracking,
                       ISNULL(c.CanPurchase, CAST(0 AS BIT)) AS CanPurchase, i.LeadTimeDays, i.MinOrderQuantity, i.OrderMultiple
                FROM inv.Items i JOIN base.Units u ON u.Id = i.UnitId LEFT JOIN inv.ItemCategories c ON c.Id = i.CategoryId
                WHERE i.Kind = 1
                """);
            e.Property(x => x.MinOrderQuantity).HasPrecision(24, 6);
            e.Property(x => x.OrderMultiple).HasPrecision(24, 6);
            e.Ignore(x => x.Text);
        });
        b.Entity<WorkOrder>(e =>
        {
            e.ToTable("WorkOrders", "prd");
            e.HasKey(x => x.Id);
            e.Property(x => x.Quantity).HasPrecision(18, 6);
            e.Property(x => x.CloseReason).HasMaxLength(300);
            e.Property(x => x.Description).HasMaxLength(500);
            foreach (var at in new[] { nameof(WorkOrder.CreatedAt), nameof(WorkOrder.UpdatedAt), nameof(WorkOrder.ReleasedAt) }) e.Property(at).HasColumnType("datetime2(0)");
            e.Ignore(x => x.DomainEvents);
        });
        b.Entity<CenterCapacity>(e =>
        {
            e.ToTable("CenterCapacities", "prd");
            e.HasKey(x => x.CostCenterId);
            e.Property(x => x.CostCenterId).ValueGeneratedNever();
            e.Property(x => x.ManHoursPerDay).HasPrecision(10, 2);
            e.Property(x => x.MachineHoursPerDay).HasPrecision(10, 2);
        });
        b.Entity<WorkOrderProgressRef>(e =>
        {
            e.HasKey(x => x.OrderId);
            e.ToSqlQuery("SELECT OrderId, DocNo, BomId, ItemId, WarehouseId, [Status], StartDate, DueDate, SalesOrderLineId, Quantity, Done, Remaining FROM prd.vWorkOrderProgress");
            foreach (var p in new[] { nameof(WorkOrderProgressRef.Quantity), nameof(WorkOrderProgressRef.Done), nameof(WorkOrderProgressRef.Remaining) }) e.Property(p).HasPrecision(24, 6);
        });
        b.Entity<WorkOrderNeedRef>(e =>
        {
            e.HasNoKey();
            e.ToSqlQuery("SELECT OrderId, DocNo, ItemId, NeedDate, Quantity FROM prd.vWorkOrderNeeds");
            e.Property(x => x.Quantity).HasPrecision(24, 6);
        });
        b.Entity<UsableStockRef>(e =>
        {
            e.HasNoKey();
            e.ToSqlQuery("""
                SELECT x.ItemId, x.WarehouseId, SUM(x.Quantity) AS Quantity
                FROM (SELECT l.ItemId, d.WarehouseId, CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END AS Quantity FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId
                      UNION ALL
                      SELECT m.ItemId, m.WarehouseId, -m.Quantity FROM inv.vLotMoves m WHERE m.[Status] <> 1 OR m.ExpiryDate < CAST(GETDATE() AS DATE)) x
                GROUP BY x.ItemId, x.WarehouseId
                """);
            e.Property(x => x.Quantity).HasPrecision(24, 6);
        });
        b.Entity<ItemSupplyRef>(e =>
        {
            e.HasKey(x => x.ItemId);
            e.ToSqlQuery("SELECT ItemId, OnHand, MinStock FROM inv.vItemSupply");
            e.Property(x => x.OnHand).HasPrecision(24, 6);
            e.Property(x => x.MinStock).HasPrecision(24, 6);
        });
        b.Entity<PurchaseNeedRef>(e =>
        {
            e.HasNoKey();
            e.ToSqlQuery("SELECT DocNo, ItemId, NeededBy, Remaining FROM pur.vRequestProgress");
            e.Property(x => x.Remaining).HasPrecision(24, 6);
        });
        b.Entity<SalesOrderLineRef>(e =>
        {
            e.HasKey(x => x.LineId);
            e.ToSqlQuery(SalesOrderLineRef.Sql);
            foreach (var p in new[] { "Quantity", "Done", "Remaining" }) e.Property(p).HasPrecision(24, 6);
            foreach (var p in new[] { "UnitPrice", "Discount" }) e.Property(p).HasPrecision(24, 4);
        });
        b.Entity<PurchaseOrderLineRef>(e =>
        {
            e.HasKey(x => x.LineId);
            e.ToSqlQuery(PurchaseOrderLineRef.Sql);
            foreach (var p in new[] { "Quantity", "Done", "Remaining" }) e.Property(p).HasPrecision(24, 6);
            foreach (var p in new[] { "UnitPrice", "Discount" }) e.Property(p).HasPrecision(24, 4);
        });
        b.Entity<WarehouseRef>(e =>
        {
            e.ToTable("Warehouses", "inv", t => t.ExcludeFromMigrations());
            e.HasKey(x => x.Id);
        });
        b.Entity<CenterRef>(e =>
        {
            e.HasKey(x => x.Id);
            // Function = 1 یعنی تولیدی (CostFunction.Production)
            e.ToSqlQuery("""
                SELECT c.Id, c.Title, c.IsActive, CAST(CASE WHEN t.[Function] = 1 THEN 1 ELSE 0 END AS bit) AS IsProduction
                FROM cost.CostCenters c JOIN cost.CostCenterTypes t ON t.Id = c.CenterTypeId
                """);
        });
        b.Entity<EmployeeRef>(e =>
        {
            e.HasKey(x => x.Id);
            e.ToSqlQuery(EmployeeRef.Sql);
            e.Property(x => x.EmployeeRate).HasPrecision(5, 2);
            e.Property(x => x.EmployerRate).HasPrecision(5, 2);
            e.Property(x => x.UnemploymentRate).HasPrecision(5, 2);
        });
        b.Entity<StockDocRef>(e =>
        {
            e.HasKey(x => x.Id);
            e.ToSqlQuery("SELECT Id, DocType, DocNo, WarehouseId FROM inv.StockDocs");
        });
        b.Entity<ProductionCostLineRef>(e =>
        {
            e.HasKey(x => x.Id);
            e.ToSqlQuery("""
                SELECT l.Id, d.SourceId AS ReportId, d.DocType, l.ItemId, l.Quantity, l.Amount,
                       ISNULL((SELECT SUM(c.Amount) FROM inv.StockLineCosts c WHERE c.LineId = l.Id AND c.Element = 2), 0) AS Labor,
                       ISNULL((SELECT SUM(c.Amount) FROM inv.StockLineCosts c WHERE c.LineId = l.Id AND c.Element = 3), 0) AS Overhead
                FROM inv.StockDocs d JOIN inv.StockDocLines l ON l.DocId = d.Id
                WHERE d.SourceModule = 'production'
                """);
        });
        b.Entity<LaborRateRef>(e =>
        {
            e.HasNoKey();
            // میانگین نرخ مبنای انتخابی ماه = جمع هزینه ÷ جمع ساعت کارکنانی که آن ساعت را دارند (همان LaborRateRun.AverageRate)
            e.ToSqlQuery("""
                SELECT p.StartDate, p.EndDate, CAST(CASE r.Basis
                    WHEN 1 THEN SUM(CASE WHEN l.PayrollHours > 0 THEN l.Cost END) / NULLIF(SUM(CASE WHEN l.PayrollHours > 0 THEN l.PayrollHours END), 0)
                    WHEN 2 THEN SUM(CASE WHEN l.PresenceHours > 0 THEN l.Cost END) / NULLIF(SUM(CASE WHEN l.PresenceHours > 0 THEN l.PresenceHours END), 0)
                    ELSE SUM(CASE WHEN l.ProductionHours > 0 THEN l.Cost END) / NULLIF(SUM(CASE WHEN l.ProductionHours > 0 THEN l.ProductionHours END), 0)
                    END AS DECIMAL(18, 2)) AS Rate
                FROM cost.LaborRateRuns r JOIN fin.FiscalPeriods p ON p.Id = r.FiscalPeriodId JOIN cost.LaborRates l ON l.RunId = r.Id
                GROUP BY p.StartDate, p.EndDate, r.Basis
                """);
        });
        b.Entity<OverheadRateRef>(e =>
        {
            e.HasNoKey();
            e.ToSqlQuery("""
                SELECT p.StartDate, p.EndDate, r.CenterId, r.Basis, r.Rate
                FROM cost.OverheadRates r JOIN fin.FiscalPeriods p ON p.Id = r.FiscalPeriodId
                """);
        });
    }
}

public static class DependencyInjection
{
    /// <summary>ثبت ماژول تولید (فرمول ساخت و گزارش تولید).</summary>
    public static IServiceCollection AddProductionModule(this IServiceCollection services)
    {
        services.AddProductionApplication();
        services.AddCompanyDatabase();
        services.AddDbContext<ProductionDbContext>((sp, options) => options.UseCompanyDatabase(sp));
        services.AddScoped<IProductionDbContext>(sp => sp.GetRequiredService<ProductionDbContext>());
        return services;
    }
}
