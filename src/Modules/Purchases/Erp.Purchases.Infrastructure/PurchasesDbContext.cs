using Erp.Database;
using Erp.Inventory.Contracts;
using Erp.Purchases.Application;
using Erp.Purchases.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Purchases.Infrastructure;

/// <summary>
/// نگاشت به جدول‌های schema pur (ساختار فقط با اسکریپت‌های پوشه database).
/// روی اتصال مشترک شرکت کار می‌کند تا فرم و سند حسابداری‌اش در یک تراکنش ثبت شوند.
/// </summary>
public class PurchasesDbContext : DbContext, IPurchasesDbContext
{
    public PurchasesDbContext(DbContextOptions<PurchasesDbContext> options, CompanyConnection connection) : base(options) =>
        connection.Enlist((tx, ct) => Database.UseTransactionAsync(tx, ct), tx => Database.UseTransaction(tx));

    public IQueryable<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public IQueryable<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public IQueryable<PartyRef> Parties => Set<PartyRef>().AsNoTracking();
    public IQueryable<ItemRef> Items => Set<ItemRef>().AsNoTracking();
    public IQueryable<StockLineRef> StockLines => Set<StockLineRef>().AsNoTracking();
    public IQueryable<PurchaseRequest> Requests => Set<PurchaseRequest>();
    public IQueryable<PurchaseInquiry> Inquiries => Set<PurchaseInquiry>();
    public IQueryable<PurchaseOrder> Orders => Set<PurchaseOrder>();
    public IQueryable<RequestLineRef> RequestLines => Set<RequestLineRef>().AsNoTracking();
    public IQueryable<PurchaseOrderLineRef> OrderLines => Set<PurchaseOrderLineRef>().AsNoTracking();
    public IQueryable<ItemSupplyRef> Supply => Set<ItemSupplyRef>().AsNoTracking();
    public IQueryable<ImportFile> ImportFiles => Set<ImportFile>();
    public IQueryable<ImportCost> ImportCosts => Set<ImportCost>();
    public IQueryable<ImportCostType> ImportCostTypes => Set<ImportCostType>();
    public IQueryable<ImportAccountRef> Accounts => Set<ImportAccountRef>().AsNoTracking();
    public IQueryable<TemplateAccountRef> TemplateAccounts => Set<TemplateAccountRef>().AsNoTracking();
    public IQueryable<RequesterRef> Employees => Set<RequesterRef>().AsNoTracking();
    public IQueryable<CenterTitleRef> Centers => Set<CenterTitleRef>().AsNoTracking();
    public IQueryable<WarehouseRef> Warehouses => Set<WarehouseRef>().AsNoTracking();
    public IQueryable<PackUnitRef> Units => Set<PackUnitRef>().AsNoTracking();

    void IPurchasesDbContext.Add<T>(T entity) => Set<T>().Add(entity);
    void IPurchasesDbContext.Remove<T>(T entity) => Set<T>().Remove(entity);
    Task<int> IPurchasesDbContext.SaveChangesAsync(CancellationToken ct) => SaveChangesAsync(ct);

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<PurchaseInvoice>(e =>
        {
            e.ToTable("PurchaseInvoices", "pur");
            e.HasKey(i => i.Id);
            e.Property(i => i.InvoiceNo).HasMaxLength(50);
            e.Property(i => i.SellerTaxId).HasMaxLength(22).IsUnicode(false);
            e.Property(i => i.GrossAmount).HasPrecision(24, 4);
            e.Property(i => i.DiscountAmount).HasPrecision(24, 4);
            e.Property(i => i.VatAmount).HasPrecision(24, 4);
            e.Property(i => i.Description).HasMaxLength(500);
            e.Property(i => i.CreatedAt).HasColumnType("datetime2(0)");
            e.Property(i => i.UpdatedAt).HasColumnType("datetime2(0)");
            e.Property(i => i.RowVer).IsRowVersion();
            e.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(i => i.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(i => i.DomainEvents);
            e.Ignore(i => i.NetAmount);
            e.Ignore(i => i.Total);
        });
        b.Entity<PurchaseInvoiceLine>(e =>
        {
            e.ToTable("PurchaseInvoiceLines", "pur", t =>
            {
                t.HasTrigger("trg_PurchaseInvoiceLines_Stock");
                t.HasTrigger("trg_PurchaseInvoiceLines_CostRuns");
            });
            e.HasKey(l => l.Id);
            e.Property(l => l.Quantity).HasPrecision(24, 6);
            e.Property(l => l.UnitPrice).HasPrecision(24, 4);
            e.Property(l => l.Discount).HasPrecision(24, 4);
            e.Property(l => l.Amount).HasPrecision(24, 4);
            e.Property(l => l.VatAmount).HasPrecision(24, 4);
            e.Property(l => l.Description).HasMaxLength(500);
        });
        b.Entity<PurchaseReturn>(e =>
        {
            e.ToTable("PurchaseReturns", "pur");
            e.HasKey(r => r.Id);
            e.Property(r => r.Amount).HasPrecision(24, 4);
            e.Property(r => r.VatAmount).HasPrecision(24, 4);
            e.Property(r => r.Description).HasMaxLength(500);
            e.Property(r => r.CreatedAt).HasColumnType("datetime2(0)");
            e.Property(r => r.UpdatedAt).HasColumnType("datetime2(0)");
            e.Property(r => r.RowVer).IsRowVersion();
            e.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.ReturnId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(r => r.DomainEvents);
            e.Ignore(r => r.Total);
        });
        b.Entity<PurchaseReturnLine>(e =>
        {
            e.ToTable("PurchaseReturnLines", "pur", t =>
            {
                t.HasTrigger("trg_PurchaseReturnLines_Quantity");
                t.HasTrigger("trg_PurchaseReturnLines_Stock");
            });
            e.HasKey(l => l.Id);
            e.Property(l => l.Quantity).HasPrecision(24, 6);
            e.Property(l => l.Amount).HasPrecision(24, 4);
            e.Property(l => l.VatAmount).HasPrecision(24, 4);
        });
        b.Entity<StockLineRef>(e =>
        {
            e.HasKey(l => l.Id);
            e.Ignore(l => l.Title);
            e.Ignore(l => l.PackText);
            e.Property(l => l.PackQuantity).HasPrecision(24, 6);
            e.Property(l => l.Quantity).HasPrecision(24, 6);
            e.Property(l => l.EnteredPrice).HasPrecision(24, 4);
            e.Property(l => l.CostAmount).HasPrecision(24, 4);
            e.ToSqlQuery(StockLineRef.Sql);
        });
        ConfigureOrders(b);
        ConfigureImports(b);
        b.Entity<PartyRef>(e =>
        {
            e.ToTable("Persons", "base", t => t.ExcludeFromMigrations());
            e.HasKey(p => p.Id);
        });
        b.Entity<ItemRef>(e =>
        {
            e.HasKey(i => i.Id);
            e.ToSqlQuery("""
                SELECT i.Id, i.Code, i.Title, i.Kind, i.IsActive, i.VatExempt, u.Title AS UnitTitle, COALESCE(t.AssetAccountId, c.InventoryAccountId) AS PurchaseAccountId, i.AssetTypeId, CAST(ISNULL(c.CanPurchase, 0) AS BIT) AS CanPurchase
                FROM inv.Items i JOIN base.Units u ON u.Id = i.UnitId
                LEFT JOIN inv.ItemCategories c ON c.Id = i.CategoryId   -- معین موجودی از نوع کالا، دارایی ثابت از نوع دارایی
                LEFT JOIN ast.AssetGroups t ON t.Id = i.AssetTypeId
                """);
        });
    }

    /// <summary>خرید خارجی (اسکریپت ۵۳).</summary>
    private static void ConfigureImports(ModelBuilder b)
    {
        b.Entity<ImportFile>(e =>
        {
            e.ToTable("ImportFiles", "pur");
            e.HasKey(f => f.Id);
            e.Property(f => f.Amount).HasPrecision(24, 4);
            e.Property(f => f.ExchangeRate).HasPrecision(19, 6);
            foreach (var p in new[] { nameof(ImportFile.CreatedAt), nameof(ImportFile.UpdatedAt) }) e.Property(p).HasColumnType("datetime2(0)");
            e.HasMany(f => f.Lines).WithOne().HasForeignKey(l => l.FileId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(f => f.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(f => f.DomainEvents);
            e.Ignore(f => f.IsInvoiced);
            e.Ignore(f => f.Rials);
        });
        b.Entity<ImportLine>(e =>
        {
            e.ToTable("ImportLines", "pur");
            e.HasKey(l => l.Id);
            foreach (var p in new[] { nameof(ImportLine.Quantity), nameof(ImportLine.UnitPrice), nameof(ImportLine.Weight) }) e.Property(p).HasPrecision(24, 6);
            e.Property(l => l.Amount).HasPrecision(24, 4);
        });
        b.Entity<ImportCost>(e =>
        {
            e.ToTable("ImportCosts", "pur");
            e.HasKey(c => c.Id);
            foreach (var p in new[] { nameof(ImportCost.CurrencyAmount), nameof(ImportCost.Amount), nameof(ImportCost.VatAmount) }) e.Property(p).HasPrecision(24, 4);
            e.Property(c => c.ExchangeRate).HasPrecision(19, 6);
            foreach (var p in new[] { nameof(ImportCost.CreatedAt), nameof(ImportCost.UpdatedAt) }) e.Property(p).HasColumnType("datetime2(0)");
            e.Ignore(c => c.DomainEvents);
        });
        b.Entity<ImportCostType>(e => { e.ToTable("ImportCostTypes", "pur"); e.HasKey(t => t.Id); });
        b.Entity<ImportAccountRef>(e =>
        {
            e.HasKey(a => a.Id);
            e.ToSqlQuery("""
                SELECT a.Id, a.Code, a.Title, CAST(CASE WHEN EXISTS (SELECT 1 FROM fin.AccountDetailLevelTypes l JOIN fin.DetailTypes t ON t.Id = l.DetailTypeId
                       WHERE l.AccountId = a.Id AND l.LevelNo = 1 AND t.SystemKey = 'lc') THEN 1 ELSE 0 END AS BIT) AS AcceptsImportFile
                FROM fin.Accounts a WHERE a.[Level] = 3
                """);
        });
        b.Entity<TemplateAccountRef>(e => { e.HasKey(t => t.Id); e.ToSqlQuery("SELECT l.Id, t.SourceDocType AS DocType, l.LineKey, l.AccountId FROM fin.PostingTemplates t JOIN fin.PostingTemplateLines l ON l.TemplateId = t.Id"); });
    }

    /// <summary>درخواست، استعلام و سفارش خرید (اسکریپت ۵۲).</summary>
    private static void ConfigureOrders(ModelBuilder b)
    {
        b.Entity<PurchaseRequest>(e =>
        {
            e.ToTable("Requests", "pur");
            e.HasKey(r => r.Id);
            foreach (var p in new[] { nameof(PurchaseRequest.CreatedAt), nameof(PurchaseRequest.UpdatedAt) }) e.Property(p).HasColumnType("datetime2(0)");
            e.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(r => r.DomainEvents);
        });
        b.Entity<PurchaseRequestLine>(e =>
        {
            e.ToTable("RequestLines", "pur");
            e.HasKey(l => l.Id);
            foreach (var p in new[] { nameof(PurchaseRequestLine.Quantity), nameof(PurchaseRequestLine.PackQuantity) }) e.Property(p).HasPrecision(24, 6);
        });
        b.Entity<PurchaseInquiry>(e =>
        {
            e.ToTable("Inquiries", "pur");
            e.HasKey(q => q.Id);
            foreach (var p in new[] { nameof(PurchaseInquiry.CreatedAt), nameof(PurchaseInquiry.UpdatedAt) }) e.Property(p).HasColumnType("datetime2(0)");
            e.HasMany(q => q.Lines).WithOne().HasForeignKey(l => l.InquiryId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(q => q.Offers).WithOne().HasForeignKey(o => o.InquiryId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(q => q.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Navigation(q => q.Offers).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(q => q.DomainEvents);
        });
        b.Entity<InquiryLine>(e =>
        {
            e.ToTable("InquiryLines", "pur");
            e.HasKey(l => l.Id);
            e.Property(l => l.Quantity).HasPrecision(24, 6);
        });
        b.Entity<InquiryOffer>(e =>
        {
            e.ToTable("InquiryOffers", "pur");
            e.HasKey(o => o.Id);
            e.HasMany(o => o.Prices).WithOne().HasForeignKey(p => p.OfferId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(o => o.Prices).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        b.Entity<InquiryPrice>(e =>
        {
            e.ToTable("InquiryPrices", "pur");
            e.HasKey(p => p.Id);
            e.Property(p => p.UnitPrice).HasPrecision(24, 4);
        });
        b.Entity<PurchaseOrder>(e =>
        {
            e.ToTable("Orders", "pur");
            e.HasKey(o => o.Id);
            foreach (var p in new[] { nameof(PurchaseOrder.GrossAmount), nameof(PurchaseOrder.DiscountAmount), nameof(PurchaseOrder.VatAmount) }) e.Property(p).HasPrecision(24, 4);
            foreach (var p in new[] { nameof(PurchaseOrder.CreatedAt), nameof(PurchaseOrder.UpdatedAt) }) e.Property(p).HasColumnType("datetime2(0)");
            e.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(o => o.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Property(o => o.ExchangeRate).HasPrecision(19, 6);
            e.Ignore(o => o.DomainEvents);
            e.Ignore(o => o.Total);
        });
        b.Entity<PurchaseOrderLine>(e =>
        {
            e.ToTable("OrderLines", "pur");
            e.HasKey(l => l.Id);
            foreach (var p in new[] { nameof(PurchaseOrderLine.Quantity), nameof(PurchaseOrderLine.PackQuantity) }) e.Property(p).HasPrecision(24, 6);
            foreach (var p in new[] { nameof(PurchaseOrderLine.UnitPrice), nameof(PurchaseOrderLine.Discount), nameof(PurchaseOrderLine.Amount), nameof(PurchaseOrderLine.VatAmount) }) e.Property(p).HasPrecision(24, 4);
        });
        b.Entity<PurchaseOrderLineRef>(e =>
        {
            e.HasKey(l => l.LineId);
            e.ToSqlQuery(PurchaseOrderLineRef.Sql);
            foreach (var p in new[] { nameof(OrderLineRef.Quantity), nameof(OrderLineRef.Done), nameof(OrderLineRef.Remaining) }) e.Property(p).HasPrecision(24, 6);
            foreach (var p in new[] { nameof(OrderLineRef.UnitPrice), nameof(OrderLineRef.Discount) }) e.Property(p).HasPrecision(24, 4);
        });
        b.Entity<RequestLineRef>(e =>
        {
            e.HasKey(l => l.LineId);
            e.ToSqlQuery("SELECT p.LineId, p.RequestId, p.DocNo, p.DocDate, p.[Status], p.NeededBy, p.RowNo, p.ItemId, p.Quantity, p.Ordered, p.Remaining, l.[Description] FROM pur.vRequestProgress p JOIN pur.RequestLines l ON l.Id = p.LineId");
            foreach (var p in new[] { nameof(RequestLineRef.Quantity), nameof(RequestLineRef.Ordered), nameof(RequestLineRef.Remaining) }) e.Property(p).HasPrecision(24, 6);
        });
        b.Entity<ItemSupplyRef>(e =>
        {
            e.HasKey(s => s.ItemId);
            e.ToSqlQuery("SELECT ItemId, OnHand, Demand, OnOrder, Requested, MinStock FROM inv.vItemSupply");
            foreach (var p in new[] { nameof(ItemSupplyRef.OnHand), nameof(ItemSupplyRef.Demand), nameof(ItemSupplyRef.OnOrder), nameof(ItemSupplyRef.Requested), nameof(ItemSupplyRef.MinStock) }) e.Property(p).HasPrecision(24, 6);
        });
        b.Entity<RequesterRef>(e => { e.HasKey(x => x.Id); e.ToSqlQuery("SELECT e.Id, p.DisplayName AS Title, e.UserId, CAST(CASE WHEN e.[Status] = 3 THEN 0 ELSE 1 END AS BIT) AS IsActive FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId"); });
        b.Entity<CenterTitleRef>(e => { e.HasKey(x => x.Id); e.ToSqlQuery("SELECT Id, Title FROM cost.CostCenters"); });
        b.Entity<WarehouseRef>(e => { e.HasKey(w => w.Id); e.ToSqlQuery("SELECT Id, Title, IsActive FROM inv.Warehouses"); });
        b.Entity<PackUnitRef>(e => { e.HasKey(u => u.Id); e.ToSqlQuery("SELECT Id, Title FROM base.Units"); });
    }
}

public static class DependencyInjection
{
    /// <summary>ثبت ماژول خرید (فاکتور خرید و برگشت). صدور سند از طریق IVoucherPosting ماژول حسابداری.</summary>
    public static IServiceCollection AddPurchasesModule(this IServiceCollection services)
    {
        services.AddPurchasesApplication();
        services.AddCompanyDatabase();
        services.AddDbContext<PurchasesDbContext>((sp, options) => options.UseCompanyDatabase(sp));
        services.AddScoped<IPurchasesDbContext>(sp => sp.GetRequiredService<PurchasesDbContext>());
        return services;
    }
}
