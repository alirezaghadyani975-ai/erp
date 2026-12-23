using Erp.BaseData.Application.Users;
using Erp.BaseData.Domain.Banks;
using Erp.BaseData.Domain.Lookups;
using Erp.BaseData.Domain.Persons;
using Erp.BaseData.Domain.Taxes;
using Microsoft.EntityFrameworkCore;

namespace Erp.BaseData.Application.Abstractions;

public interface IBaseDataDbContext
{
    DbSet<Person> Persons { get; }
    DbSet<PersonRoleType> PersonRoleTypes { get; }
    DbSet<PersonAttachment> PersonAttachments { get; }
    DbSet<LookupCategory> LookupCategories { get; }
    DbSet<LookupItem> LookupItems { get; }
    DbSet<Bank> Banks { get; }
    DbSet<VatRate> VatRates { get; }

    /// <summary>وضعیت‌های کاربر (base.UserStates)؛ بیرون از ChangeTracker تا در لاگ تغییرات نیاید.</summary>
    Task<UserStateDto?> GetUserStateAsync(int userId, byte kind, string key, CancellationToken ct);
    /// <summary>بدون Payload.</summary>
    Task<List<UserStateDto>> ListUserStatesAsync(int userId, byte kind, CancellationToken ct);
    Task SaveUserStateAsync(int userId, byte kind, string key, string? title, string payload, DateTime nowUtc, CancellationToken ct);
    Task DeleteUserStateAsync(int userId, byte kind, string key, CancellationToken ct);
    Task DeleteUserStatesBeforeAsync(int userId, byte kind, DateTime beforeUtc, CancellationToken ct);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

