using Erp.Database;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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

    public IQueryable<FormQuery> Queries => Set<FormQuery>();
    public IQueryable<FormConnection> Connections => Set<FormConnection>();
    public IQueryable<CustomReport> Reports => Set<CustomReport>();
    public IQueryable<BusinessProcess> Processes => Set<BusinessProcess>();
    public IQueryable<ProcessVersion> ProcessVersions => Set<ProcessVersion>();
    public IQueryable<ProcessInstance> Instances => Set<ProcessInstance>();
    public IQueryable<ProcessTask> Tasks => Set<ProcessTask>();
    public IQueryable<ProcessNotice> Notices => Set<ProcessNotice>();

    public Task<int> PersonOfEmployeeAsync(int employeeId, CancellationToken ct) =>
        Database.SqlQuery<int>($"SELECT PersonId AS Value FROM hr.Employees WHERE Id = {employeeId}").FirstOrDefaultAsync(ct);

    public async Task<List<AssigneeRef>> PositionsAsync(CancellationToken ct) =>
        (await Database.SqlQuery<PositionRow>($"""
            SELECT p.Id, CONCAT(s.Title, N' (', u.Title, N')') AS Title
            FROM hr.Positions p
            CROSS APPLY (SELECT TOP (1) x.Title, x.OrgUnitId FROM hr.PositionStates x WHERE x.PositionId = p.Id ORDER BY CASE WHEN x.FromDate <= CAST(GETDATE() AS DATE) THEN 0 ELSE 1 END, x.FromDate DESC) s
            CROSS APPLY (SELECT TOP (1) x.Title FROM hr.OrgUnitStates x WHERE x.OrgUnitId = s.OrgUnitId ORDER BY CASE WHEN x.FromDate <= CAST(GETDATE() AS DATE) THEN 0 ELSE 1 END, x.FromDate DESC) u
            WHERE p.EndDate IS NULL OR p.EndDate >= CAST(GETDATE() AS DATE)
            """).ToListAsync(ct)).OrderBy(p => p.Title).Select(p => new AssigneeRef(p.Id, p.Title)).ToList();

    private sealed record PositionRow(int Id, string Title);

    public async Task<Dictionary<string, object?>?> ReadRowAsync(string sql, long id, CancellationToken ct)
    {
        await Database.OpenConnectionAsync(ct);
        try
        {
            await using var cmd = Database.GetDbConnection().CreateCommand();
            cmd.Transaction = Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = sql;
            var p = cmd.CreateParameter();
            (p.ParameterName, p.Value) = ("@id", id);
            cmd.Parameters.Add(p);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            return Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i));
        }
        finally { await Database.CloseConnectionAsync(); }
    }

    /// <summary>جدول‌های داخلی (لاگ، ترجیح کاربر، نسخه طرح‌ها) در راهنمای پرس‌وجو نمی‌آیند.</summary>
    public async Task<string> DescribeTablesAsync(CancellationToken ct) => string.Join("\n", await Database.SqlQuery<string>($"""
        SELECT CONCAT(s.name, '.', o.name, ': ', STRING_AGG(CAST(c.name AS NVARCHAR(MAX)), ', ') WITHIN GROUP (ORDER BY c.column_id)) AS Value
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id JOIN sys.columns c ON c.object_id = o.object_id
        WHERE o.type IN ('U', 'V') AND s.name IN ('base', 'fin', 'sls', 'pur', 'exp', 'trs', 'inv', 'prd', 'cost', 'hr', 'pay', 'ast', 'frm')
          AND o.name NOT IN ('UserStates', 'Attachments', 'AttachmentContents', 'CompanyLogo', 'Connections', 'Queries', 'Reports', 'FormVersions') AND c.name NOT IN ('RowVer', 'DraftJson')
        GROUP BY s.name, o.name
        """).ToListAsync(ct));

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
        m.Entity<FormQuery>(b =>
        {
            b.ToTable("Queries", "frm");
            b.Property(q => q.Code).HasMaxLength(20).IsUnicode(false);
            b.Property(q => q.CreatedAt).HasColumnType("datetime2(0)");
            b.Ignore(q => q.DomainEvents);
            b.Ignore(q => q.Shape);
        });
        m.Entity<FormConnection>(b =>
        {
            b.ToTable("Connections", "frm");
            b.Property(c => c.Code).HasMaxLength(20).IsUnicode(false);
            b.Property(c => c.HeaderName).HasMaxLength(60).IsUnicode(false);
            b.Property(c => c.SecretData).HasAnnotation(AuditInterceptor.NoAudit, true);
            b.Ignore(c => c.DomainEvents);
        });
        m.Entity<CustomReport>(b =>
        {
            b.ToTable("Reports", "frm");
            b.Property(r => r.Code).HasMaxLength(20).IsUnicode(false);
            b.Property(r => r.DefinitionJson).HasAnnotation(AuditInterceptor.NoAudit, true);
            b.Property(r => r.CreatedAt).HasColumnType("datetime2(0)");
            b.Ignore(r => r.DomainEvents);
            b.Ignore(r => r.Definition);
        });
        m.Entity<BusinessProcess>(b =>
        {
            b.ToTable("Processes", "wf");
            b.Property(p => p.Code).HasMaxLength(20).IsUnicode(false);
            b.Property(p => p.Subject).HasMaxLength(50).IsUnicode(false);
            b.Property(p => p.DraftJson).HasAnnotation(AuditInterceptor.NoAudit, true);
            b.Property(p => p.CreatedAt).HasColumnType("datetime2(0)");
            b.Ignore(p => p.DomainEvents);
            b.Ignore(p => p.Published);
            b.Ignore(p => p.HasUnpublishedChanges);
            b.HasMany(p => p.Versions).WithOne().HasForeignKey(v => v.ProcessId);
            b.Navigation(p => p.Versions).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        m.Entity<ProcessVersion>(b =>
        {
            b.ToTable("ProcessVersions", "wf", t => t.HasTrigger("trg_ProcessVersions_Immutable"));
            b.Property(v => v.DefinitionJson).HasAnnotation(AuditInterceptor.NoAudit, true);
            b.Property(v => v.PublishedAt).HasColumnType("datetime2(0)");
        });
        m.Entity<ProcessInstance>(b =>
        {
            b.ToTable("Instances", "wf");
            b.Property(i => i.EntityName).HasMaxLength(50).IsUnicode(false);
            b.Property(i => i.DataJson).HasAnnotation(AuditInterceptor.NoAudit, true);
            foreach (var p in new[] { nameof(ProcessInstance.StartedAt), nameof(ProcessInstance.EndedAt) }) b.Property(p).HasColumnType("datetime2(0)");
            b.Ignore(i => i.DomainEvents);
            b.Ignore(i => i.Active);
            b.Ignore(i => i.IsRunning);
            b.HasMany(i => i.Tokens).WithOne().HasForeignKey(t => t.InstanceId).OnDelete(DeleteBehavior.Cascade);
            b.HasMany(i => i.Tasks).WithOne().HasForeignKey(t => t.InstanceId).OnDelete(DeleteBehavior.Cascade);
            b.HasMany(i => i.Events).WithOne().HasForeignKey(e => e.InstanceId).OnDelete(DeleteBehavior.Cascade);
            foreach (var n in new[] { nameof(ProcessInstance.Tokens), nameof(ProcessInstance.Tasks), nameof(ProcessInstance.Events) }) b.Navigation(n).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        m.Entity<ProcessToken>(b =>
        {
            b.ToTable("Tokens", "wf");
            b.Property(t => t.NodeKey).HasMaxLength(10).IsUnicode(false);
            b.Property(t => t.FromKey).HasMaxLength(10).IsUnicode(false);
            foreach (var p in new[] { nameof(ProcessToken.EnteredAt), nameof(ProcessToken.LeftAt), nameof(ProcessToken.DueAt) }) b.Property(p).HasColumnType("datetime2(0)");
        });
        m.Entity<ProcessTask>(b =>
        {
            b.ToTable("Tasks", "wf");
            b.Property(t => t.State).HasColumnName("Status");
            b.Property(t => t.NodeKey).HasMaxLength(10).IsUnicode(false);
            b.Property(t => t.OutcomeKey).HasMaxLength(10).IsUnicode(false);
            foreach (var p in new[] { nameof(ProcessTask.CreatedAt), nameof(ProcessTask.OpenedAt), nameof(ProcessTask.DueAt), nameof(ProcessTask.LateAt), nameof(ProcessTask.DoneAt) }) b.Property(p).HasColumnType("datetime2(0)");
            b.Ignore(t => t.People);
            b.HasOne(t => t.Token).WithMany().HasForeignKey(t => t.TokenId).OnDelete(DeleteBehavior.ClientCascade);
            b.HasMany(t => t.Users).WithOne().HasForeignKey(u => u.TaskId).OnDelete(DeleteBehavior.Cascade);
            b.Navigation(t => t.Users).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        m.Entity<ProcessTaskUser>(b =>
        {
            b.ToTable("TaskUsers", "wf");
            b.Ignore(u => u.Person);
        });
        m.Entity<ProcessEvent>(b =>
        {
            b.ToTable("Events", "wf");
            b.Property(e => e.At).HasColumnType("datetime2(0)");
            b.Property(e => e.NodeKey).HasMaxLength(10).IsUnicode(false);
        });
        m.Entity<ProcessNotice>(b =>
        {
            b.ToTable("Notices", "wf");
            foreach (var p in new[] { nameof(ProcessNotice.CreatedAt), nameof(ProcessNotice.ReadAt) }) b.Property(p).HasColumnType("datetime2(0)");
            b.HasOne(n => n.Instance).WithMany().HasForeignKey(n => n.InstanceId).OnDelete(DeleteBehavior.Cascade);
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
        services.AddScoped<IQueryRunner, QueryRunner>();
        services.AddScoped<IChangeGuard, ProcessChangeGuard>();
        return services;
    }
}
