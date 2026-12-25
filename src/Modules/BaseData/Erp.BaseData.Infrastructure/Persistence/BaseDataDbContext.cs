using Erp.BaseData.Application.Abstractions;
using Erp.BaseData.Application.Companies;
using Erp.BaseData.Application.Users;
using Erp.BaseData.Domain.Attachments;
using Erp.BaseData.Domain.Banks;
using Erp.BaseData.Domain.Companies;
using Erp.BaseData.Domain.Lookups;
using Erp.BaseData.Domain.Persons;
using Erp.BaseData.Domain.Taxes;
using Erp.Database;
using Microsoft.EntityFrameworkCore;

namespace Erp.BaseData.Infrastructure.Persistence;

/// <summary>
/// نگاشت به جدول‌های schema base (اشخاص، جداول پایه، بانک‌ها). ساختار فقط با اسکریپت‌های پوشه database.
/// روی اتصال مشترک شرکت (CompanyConnection) کار می‌کند تا با حسابداری در یک تراکنش باشد.
/// </summary>
public class BaseDataDbContext : DbContext, IBaseDataDbContext
{
    public BaseDataDbContext(DbContextOptions<BaseDataDbContext> options, CompanyConnection connection) : base(options) =>
        connection.Enlist((tx, ct) => Database.UseTransactionAsync(tx, ct), tx => Database.UseTransaction(tx));

    public DbSet<Person> Persons => Set<Person>();
    public DbSet<PersonRoleType> PersonRoleTypes => Set<PersonRoleType>();
    public DbSet<PersonAttachment> PersonAttachments => Set<PersonAttachment>();
    public DbSet<LookupCategory> LookupCategories => Set<LookupCategory>();
    public DbSet<LookupItem> LookupItems => Set<LookupItem>();
    public DbSet<Bank> Banks => Set<Bank>();
    public DbSet<VatRate> VatRates => Set<VatRate>();
    public DbSet<WorkYear> WorkYears => Set<WorkYear>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();

    public Task<CompanyLogo?> GetCompanyLogoAsync(CancellationToken ct) =>
        Database.SqlQuery<CompanyLogo>($"SELECT ContentType, Content FROM base.CompanyLogo").FirstOrDefaultAsync(ct);

    public async Task SaveCompanyLogoAsync(CompanyLogo? logo, CancellationToken ct)
    {
        if (logo is null) { await Database.ExecuteSqlAsync($"DELETE base.CompanyLogo", ct); return; }
        var changed = await Database.ExecuteSqlAsync($"UPDATE base.CompanyLogo SET ContentType = {logo.ContentType}, Content = {logo.Content}", ct);
        if (changed == 0)
            await Database.ExecuteSqlAsync($"INSERT base.CompanyLogo (CompanyId, ContentType, Content) VALUES ({CompanyProfile.TheId}, {logo.ContentType}, {logo.Content})", ct);
    }

    public Task SaveAttachmentContentAsync(int attachmentId, byte[] content, CancellationToken ct) =>
        Database.ExecuteSqlInterpolatedAsync($"INSERT base.AttachmentContents (AttachmentId, Content) VALUES ({attachmentId}, {content})", ct);

    public Task<byte[]?> GetAttachmentContentAsync(int attachmentId, CancellationToken ct) =>
        Database.SqlQuery<byte[]?>($"SELECT Content AS Value FROM base.AttachmentContents WHERE AttachmentId = {attachmentId}").FirstOrDefaultAsync(ct);

    public Task<UserStateDto?> GetUserStateAsync(int userId, byte kind, string key, CancellationToken ct) =>
        Database.SqlQuery<UserStateDto>($"""
            SELECT StateKey, Title, Payload, UpdatedAt FROM base.UserStates WHERE UserId = {userId} AND Kind = {kind} AND StateKey = {key}
            """).FirstOrDefaultAsync(ct);

    public Task<List<UserStateDto>> ListUserStatesAsync(int userId, byte kind, CancellationToken ct) =>
        Database.SqlQuery<UserStateDto>($"""
            SELECT StateKey, Title, '' AS Payload, UpdatedAt FROM base.UserStates WHERE UserId = {userId} AND Kind = {kind}
            """).OrderByDescending(s => s.UpdatedAt).ToListAsync(ct);

    public Task SaveUserStateAsync(int userId, byte kind, string key, string? title, string payload, DateTime nowUtc, CancellationToken ct) =>
        Database.ExecuteSqlInterpolatedAsync($"""
            MERGE base.UserStates WITH (HOLDLOCK) AS t
            USING (SELECT {userId} AS UserId, {kind} AS Kind, {key} AS StateKey) AS s
                ON t.UserId = s.UserId AND t.Kind = s.Kind AND t.StateKey = s.StateKey
            WHEN MATCHED THEN UPDATE SET Title = {title}, Payload = {payload}, UpdatedAt = {nowUtc}
            WHEN NOT MATCHED THEN INSERT (UserId, Kind, StateKey, Title, Payload, UpdatedAt)
                VALUES ({userId}, {kind}, {key}, {title}, {payload}, {nowUtc});
            """, ct);

    public Task DeleteUserStateAsync(int userId, byte kind, string key, CancellationToken ct) =>
        Database.ExecuteSqlInterpolatedAsync($"DELETE base.UserStates WHERE UserId = {userId} AND Kind = {kind} AND StateKey = {key}", ct);

    public Task DeleteUserStatesBeforeAsync(int userId, byte kind, DateTime beforeUtc, CancellationToken ct) =>
        Database.ExecuteSqlInterpolatedAsync($"DELETE base.UserStates WHERE UserId = {userId} AND Kind = {kind} AND UpdatedAt < {beforeUtc}", ct);

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BaseDataDbContext).Assembly);
}
