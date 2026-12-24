using Erp.Personnel.Application;
using Erp.Security.Application;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Infrastructure;

public sealed record CompanyUserDto(int Id, string UserName, string DisplayName);

/// <summary>کاربران فعال شرکت جاری (از دیتابیس مرکزی) برای وصل کردن به کارمند؛ فقط نام، بدون نقش و دسترسی.</summary>
public sealed class CompanyUserDirectory(ISecurityDbContext db, IAccessControl access, AppSession session)
{
    public async Task<List<CompanyUserDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgUsers);
        var company = session.Info!.CompanyId;
        return await db.Users.Where(u => u.IsActive && (u.IsSystemAdmin || db.UserCompanies.Any(c => c.UserId == u.Id && c.CompanyId == company)))
            .OrderBy(u => u.DisplayName).Select(u => new CompanyUserDto(u.Id, u.UserName, u.DisplayName)).ToListAsync(ct);
    }
}
