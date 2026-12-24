using Erp.Assets.Application;
using Erp.Assets.Domain;
using Erp.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Assets.Infrastructure;

/// <summary>نگاشت به جدول‌های schema ast (ساختار فقط با اسکریپت‌های پوشه database).</summary>
public class AssetsDbContext : DbContext, IAssetsDbContext
{
    public AssetsDbContext(DbContextOptions<AssetsDbContext> options, CompanyConnection connection) : base(options) =>
        connection.Enlist((tx, ct) => Database.UseTransactionAsync(tx, ct), tx => Database.UseTransaction(tx));

    public IQueryable<AssetGroup> Groups => Set<AssetGroup>();
    public IQueryable<SmallAssetLimit> Limits => Set<SmallAssetLimit>();
    public IQueryable<Asset> Assets => Set<Asset>();
    public IQueryable<AssetDoc> Docs => Set<AssetDoc>();
    public IQueryable<DepreciationRun> Runs => Set<DepreciationRun>();
    public IQueryable<ReceiptLineRef> ReceiptLines => Set<ReceiptLineRef>().AsNoTracking();
    public IQueryable<PurchaseInvoiceRef> PurchaseInvoices => Set<PurchaseInvoiceRef>().AsNoTracking();
    public IQueryable<AccountRef> Accounts => Set<AccountRef>().AsNoTracking();
    public IQueryable<PeriodRef> Periods => Set<PeriodRef>().AsNoTracking();
    public IQueryable<FactorRef> Factors => Set<FactorRef>().AsNoTracking();
    public IQueryable<CenterRef> Centers => Set<CenterRef>().AsNoTracking();
    public IQueryable<PersonRef> Persons => Set<PersonRef>().AsNoTracking();
    public IQueryable<LocationRef> Locations => Set<LocationRef>().AsNoTracking();

    public async Task<Dictionary<int, decimal>> LedgerBalancesAsync(IReadOnlyCollection<int> accountIds, DateOnly toDate, CancellationToken ct)
    {
        if (accountIds.Count == 0) return [];
        var json = System.Text.Json.JsonSerializer.Serialize(accountIds.Distinct());
        // سال بسته‌شده: اختتامیه و افتتاحیه خودکار یکدیگر را خنثی می‌کنند، پس همه سندها جمع می‌شوند
        var rows = await Database.SqlQuery<LedgerRow>($"""
            WITH ids AS (SELECT CAST([value] AS INT) AS Id FROM OPENJSON({json}))
            SELECT l.AccountId, SUM(l.Debit - l.Credit) AS Balance
              FROM fin.VoucherLines l JOIN fin.Vouchers v ON v.Id = l.VoucherId JOIN ids ON ids.Id = l.AccountId
             WHERE v.[Status] IN (2, 3) AND v.VoucherDate <= {toDate}
               AND NOT (v.VoucherType = 4 AND NOT EXISTS (SELECT 1 FROM fin.Vouchers o WHERE o.VoucherType = 1 AND o.SourceModule = 'accounting' AND o.[Status] IN (2, 3)
                                                                                         AND o.VoucherDate > v.VoucherDate AND o.VoucherDate <= {toDate}))
             GROUP BY l.AccountId
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.AccountId, r => r.Balance);
    }

    private sealed class LedgerRow
    {
        public int AccountId { get; init; }
        public decimal Balance { get; init; }
    }

    void IAssetsDbContext.Add<T>(T entity) => Set<T>().Add(entity);
    void IAssetsDbContext.Remove<T>(T entity) => Set<T>().Remove(entity);
    Task<int> IAssetsDbContext.SaveChangesAsync(CancellationToken ct) => SaveChangesAsync(ct);

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<AssetGroup>(b =>
        {
            b.ToTable("AssetGroups", "ast");
            b.Property(g => g.Title).HasMaxLength(100);
            b.Property(g => g.AnnualRate).HasPrecision(9, 4);
            b.Property(g => g.RateNote).HasMaxLength(300);
            b.Ignore(g => g.DomainEvents);
        });
        m.Entity<SmallAssetLimit>(b =>
        {
            b.ToTable("SmallAssetLimits", "ast");
            b.HasKey(l => l.PersianYear);
            b.Property(l => l.PersianYear).ValueGeneratedNever();
            b.Property(l => l.TradeLimit).HasPrecision(24, 4);
            b.Property(l => l.Percent).HasPrecision(5, 2);
            b.Ignore(l => l.Limit);
        });
        m.Entity<Asset>(b =>
        {
            b.ToTable("Assets", "ast");
            b.Property(a => a.Code).HasMaxLength(20);
            b.Property(a => a.Title).HasMaxLength(200);
            b.Property(a => a.SerialNo).HasMaxLength(50);
            b.Property(a => a.Notes).HasMaxLength(500);
            b.Property(a => a.AnnualRate).HasPrecision(9, 4);
            b.Property(a => a.SalvageValue).HasPrecision(24, 4);
            b.Property(a => a.OpeningAccumulated).HasPrecision(24, 4);
            b.Property(a => a.CreatedAt).HasColumnType("datetime2(0)");
            b.Property(a => a.UpdatedAt).HasColumnType("datetime2(0)");
            b.Property(a => a.RowVer).IsRowVersion();
            b.Ignore(a => a.DomainEvents);
        });
        m.Entity<AssetDoc>(b =>
        {
            b.ToTable("AssetDocs", "ast");
            b.Property(d => d.Amount).HasPrecision(24, 4);
            b.Property(d => d.VatAmount).HasPrecision(24, 4);
            b.Property(d => d.OutCost).HasPrecision(24, 4);
            b.Property(d => d.OutAccumulated).HasPrecision(24, 4);
            b.Property(d => d.InvoiceNo).HasMaxLength(50);
            b.Property(d => d.Description).HasMaxLength(500);
            b.Property(d => d.CreatedAt).HasColumnType("datetime2(0)");
            b.Ignore(d => d.IsOut);
            b.Ignore(d => d.Total);
            b.Ignore(d => d.Gain);
            b.Ignore(d => d.PostingDocType);
            b.Ignore(d => d.DomainEvents);
        });
        m.Entity<DepreciationRun>(b =>
        {
            b.ToTable("DepreciationRuns", "ast");
            b.Property(r => r.RunAt).HasColumnType("datetime2(0)");
            b.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.RunId).OnDelete(DeleteBehavior.Cascade);
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        m.Entity<DepreciationLine>(b =>
        {
            b.ToTable("DepreciationLines", "ast", t => t.HasTrigger("trg_DepreciationLines_Check"));
            b.Property(l => l.Amount).HasPrecision(24, 4);
        });
        m.Entity<ReceiptLineRef>().ToSqlQuery("""
            SELECT l.Id, l.ItemId, d.WarehouseId, w.Title AS WarehouseTitle
            FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId JOIN inv.Warehouses w ON w.Id = d.WarehouseId WHERE d.DocType = 2
            """);
        m.Entity<PurchaseInvoiceRef>().ToSqlQuery("SELECT Id, DocNo FROM pur.PurchaseInvoices");
        m.Entity<AccountRef>().ToSqlQuery("SELECT Id, Code, Title, IsActive FROM fin.Accounts WHERE [Level] = 3");
        m.Entity<PeriodRef>().ToSqlQuery("""
            SELECT p.Id, p.FiscalYearId, p.PeriodNo, p.Title, p.StartDate, p.EndDate, CAST(CASE WHEN p.[Status] = 1 AND y.[Status] = 1 THEN 1 ELSE 0 END AS BIT) AS IsOpen, y.StartDate AS YearStart
            FROM fin.FiscalPeriods p JOIN fin.FiscalYears y ON y.Id = p.FiscalYearId
            """);
        m.Entity<FactorRef>().ToSqlQuery("SELECT Id, Title, Nature, IsActive FROM cost.CostFactors");
        m.Entity<CenterRef>().ToSqlQuery("SELECT Id, Title, IsActive FROM cost.CostCenters");
        m.Entity<PersonRef>().ToSqlQuery("SELECT Id, DisplayName, IsActive FROM base.Persons");
        m.Entity<LocationRef>().ToSqlQuery("SELECT i.Id, i.Title FROM base.LookupItems i JOIN base.LookupCategories c ON c.Id = i.CategoryId WHERE c.Code = 'asset_location'");
    }
}

public static class DependencyInjection
{
    /// <summary>ثبت ماژول دارایی ثابت؛ سند از IVoucherPosting حسابداری و تسویه از IInvoiceSettlements خزانه‌داری.</summary>
    public static IServiceCollection AddAssetsModule(this IServiceCollection services)
    {
        services.AddAssetsApplication();
        services.AddCompanyDatabase();
        services.AddDbContext<AssetsDbContext>((sp, options) => options.UseCompanyDatabase(sp));
        services.AddScoped<IAssetsDbContext>(sp => sp.GetRequiredService<AssetsDbContext>());
        return services;
    }
}
