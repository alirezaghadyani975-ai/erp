using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.Security.Application;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Infrastructure;

/// <summary>کاربران و نقش‌های شرکت جاری برای مسئول مرحله‌های فرایند؛ فقط نام.</summary>
public sealed class UserDirectory(ISecurityDbContext db, AppSession session) : IUserDirectory
{
    private List<AppUserRef>? _users;

    public async Task<List<AppUserRef>> UsersAsync(CancellationToken ct)
    {
        var company = session.Info!.CompanyId;
        return _users ??= await db.Users.AsNoTracking().Where(u => u.IsActive && (u.IsSystemAdmin || db.UserCompanies.Any(c => c.UserId == u.Id && c.CompanyId == company)))
            .OrderBy(u => u.DisplayName).Select(u => new AppUserRef(u.Id, u.UserName, u.DisplayName)).ToListAsync(ct);
    }

    public Task<List<AssigneeRef>> RolesAsync(CancellationToken ct) =>
        db.Roles.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Title).Select(r => new AssigneeRef(r.Id, r.Title)).ToListAsync(ct);

    public async Task<List<AppUserRef>> InRolesAsync(IReadOnlyCollection<int> roleIds, CancellationToken ct)
    {
        var company = session.Info!.CompanyId;
        return await db.Users.AsNoTracking().Where(u => u.IsActive && db.UserCompanies.Any(c => c.UserId == u.Id && c.CompanyId == company && c.Roles.Any(r => roleIds.Contains(r.RoleId))))
            .OrderBy(u => u.DisplayName).Select(u => new AppUserRef(u.Id, u.UserName, u.DisplayName)).ToListAsync(ct);
    }
}
