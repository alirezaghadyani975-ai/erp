using Erp.Database;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Forms.Infrastructure;

/// <summary>نگاشت به جدول‌های schema frm (ساختار فقط با اسکریپت‌های پوشه database).</summary>
public class FormsDbContext : DbContext, IFormsDbContext
{
    public FormsDbContext(DbContextOptions<FormsDbContext> options, CompanyConnection connection) : base(options) =>
        connection.Enlist((tx, ct) => Database.UseTransactionAsync(tx, ct), tx => Database.UseTransaction(tx));

    public IQueryable<CustomForm> Forms => Set<CustomForm>();
    public IQueryable<CustomFormVersion> Versions => Set<CustomFormVersion>();
    public IQueryable<FormRecord> Records => Set<FormRecord>();
    public IQueryable<FormRecordValue> Values => Set<FormRecordValue>();
    public IQueryable<ReferenceRow> References => Set<ReferenceRow>().AsNoTracking();
    public IQueryable<UserEmployeeRow> UserEmployees => Set<UserEmployeeRow>().AsNoTracking();

    void IFormsDbContext.Add<T>(T entity) => Set<T>().Add(entity);
    void IFormsDbContext.Remove<T>(T entity) => Set<T>().Remove(entity);
    Task<int> IFormsDbContext.SaveChangesAsync(CancellationToken ct) => SaveChangesAsync(ct);

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<CustomForm>(b =>
        {
            b.ToTable("Forms", "frm");
            b.Property(f => f.Code).HasMaxLength(20).IsUnicode(false);
            b.Property(f => f.Title).HasMaxLength(100);
            // خود طرح در لاگ تغییرات نمی‌آید (بلند و ناخوانا)؛ شماره Revision نشان می‌دهد چه کسی کی طرح را عوض کرده است
            b.Property(f => f.DraftJson).HasAnnotation(AuditInterceptor.NoAudit, true);
            b.Property(f => f.CreatedAt).HasColumnType("datetime2(0)");
            b.Ignore(f => f.DomainEvents);
            b.Ignore(f => f.Published);
            b.Ignore(f => f.HasUnpublishedChanges);
            b.HasMany(f => f.Versions).WithOne().HasForeignKey(v => v.FormId);
            b.Navigation(f => f.Versions).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        m.Entity<CustomFormVersion>(b =>
        {
            b.ToTable("FormVersions", "frm", t => t.HasTrigger("trg_FormVersions_Immutable"));
            b.Property(v => v.DefinitionJson).HasAnnotation(AuditInterceptor.NoAudit, true);
            b.Property(v => v.PublishedAt).HasColumnType("datetime2(0)");
        });
        m.Entity<FormRecord>(b =>
        {
            b.ToTable("Records", "frm");
            b.Property(r => r.CreatedAt).HasColumnType("datetime2(0)");
            b.Property(r => r.UpdatedAt).HasColumnType("datetime2(0)");
            b.Ignore(r => r.DomainEvents);
            b.HasMany(r => r.Values).WithOne().HasForeignKey(v => v.RecordId).OnDelete(DeleteBehavior.Cascade);
            b.Navigation(r => r.Values).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        m.Entity<FormRecordValue>(b =>
        {
            b.ToTable("RecordValues", "frm");
            b.Property(v => v.TableKey).HasMaxLength(10).IsUnicode(false);
            b.Property(v => v.FieldKey).HasMaxLength(10).IsUnicode(false);
            b.Property(v => v.TextValue).HasMaxLength(4000);
            b.Property(v => v.NumberValue).HasPrecision(28, 6);
            b.Property(v => v.RefKind).HasMaxLength(40).IsUnicode(false);
            b.HasIndex(v => new { v.RecordId, v.TableKey, v.RowNo, v.FieldKey }).IsUnique(); // ترتیب حذف پیش از درج
        });
        m.Entity<ReferenceRow>(b =>
        {
            b.HasNoKey();
            b.ToSqlQuery("""
                SELECT CAST(8 AS TINYINT) AS Kind, CAST(Id AS BIGINT) AS Id, CAST(NULL AS VARCHAR(40)) AS Source, CAST(NULL AS NVARCHAR(50)) AS Code, DisplayName AS Title, IsActive FROM base.Persons
                UNION ALL SELECT CAST(9 AS TINYINT), CAST(e.Id AS BIGINT), NULL, CAST(e.PersonnelNo AS NVARCHAR(50)), p.DisplayName, CAST(CASE WHEN e.[Status] = 3 THEN 0 ELSE 1 END AS BIT)
                          FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId
                UNION ALL SELECT CAST(10 AS TINYINT), CAST(Id AS BIGINT), NULL, CAST(Code AS NVARCHAR(50)), Title, IsActive FROM inv.Items
                UNION ALL SELECT CAST(11 AS TINYINT), CAST(Id AS BIGINT), NULL, NULL, Title, IsActive FROM cost.CostCenters
                UNION ALL SELECT CAST(12 AS TINYINT), CAST(u.Id AS BIGINT), NULL, CAST(u.Code AS NVARCHAR(50)), s.Title, CAST(CASE WHEN u.EndDate < CAST(GETDATE() AS DATE) THEN 0 ELSE 1 END AS BIT)
                          FROM hr.OrgUnits u CROSS APPLY (SELECT TOP (1) x.Title FROM hr.OrgUnitStates x WHERE x.OrgUnitId = u.Id ORDER BY CASE WHEN x.FromDate <= CAST(GETDATE() AS DATE) THEN 0 ELSE 1 END, x.FromDate DESC) s
                UNION ALL SELECT CAST(13 AS TINYINT), CAST(i.Id AS BIGINT), CAST(c.Code AS VARCHAR(40)), CAST(i.Code AS NVARCHAR(50)), i.Title, i.IsActive
                          FROM base.LookupItems i JOIN base.LookupCategories c ON c.Id = i.CategoryId
                """);
        });
        m.Entity<UserEmployeeRow>(b =>
        {
            b.HasNoKey();
            b.ToSqlQuery("SELECT e.UserId, e.Id AS EmployeeId, p.DisplayName AS Name FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId WHERE e.UserId IS NOT NULL AND e.[Status] <> 3");
        });
    }
}

public static class DependencyInjection
{
    /// <summary>ثبت ماژول فرم‌ساز (فرم‌های طراحی‌شده خود شرکت).</summary>
    public static IServiceCollection AddFormsModule(this IServiceCollection services)
    {
        services.AddFormsApplication();
        services.AddCompanyDatabase();
        services.AddDbContext<FormsDbContext>((sp, options) => options.UseCompanyDatabase(sp));
        services.AddScoped<IFormsDbContext>(sp => sp.GetRequiredService<FormsDbContext>());
        return services;
    }
}
