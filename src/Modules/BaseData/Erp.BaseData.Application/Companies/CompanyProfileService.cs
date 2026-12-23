using Erp.BaseData.Application.Abstractions;
using Erp.BaseData.Domain.Companies;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.BaseData.Application.Companies;

public sealed record CompanyProfileDto(string? Name, string? NationalId = null, string? EconomicCode = null, string? RegistrationNo = null,
    int? CityId = null, string? Address = null, string? PostalCode = null, string? Phone = null, string? InvoiceNote = null);

/// <summary>طرف یک فرم چاپی (خود شرکت، مشتری یا تأمین‌کننده).</summary>
/// <param name="Address">استان، شهر و نشانی در یک سطر.</param>
public sealed record PrintParty(string Name, string? NationalId, string? EconomicCode, string? RegistrationNo, string? Address,
    string? PostalCode, string? Phone);

public sealed class CompanyLogo
{
    public string ContentType { get; init; } = "";
    public byte[] Content { get; init; } = [];
}

/// <summary>مشخصات شرکت و نشان آن. خواندن آزاد است (همه فرم‌های چاپی لازمش دارند)؛ اصلاح مجوز می‌خواهد.</summary>
public class CompanyProfileService(IBaseDataDbContext db, IAccessControl access)
{
    /// <summary>null = هنوز ثبت نشده است.</summary>
    public async Task<CompanyProfileDto?> GetAsync(CancellationToken ct) =>
        await db.CompanyProfiles.AsNoTracking().Select(c => new CompanyProfileDto(c.Name, c.NationalId, c.EconomicCode, c.RegistrationNo, c.CityId,
            c.Address, c.PostalCode, c.Phone, c.InvoiceNote)).FirstOrDefaultAsync(ct);

    public async Task SaveAsync(CompanyProfileDto r, CancellationToken ct)
    {
        access.Demand(BaseDataPermissions.Company);
        var c = await db.CompanyProfiles.FirstOrDefaultAsync(ct);
        if (c is null) db.CompanyProfiles.Add(c = new CompanyProfile(r.Name ?? ""));
        if (r.CityId is int city && !await db.LookupItems.AnyAsync(i => i.Id == city && db.LookupCategories.Any(l => l.Id == i.CategoryId && l.Code == Domain.Lookups.LookupCodes.City), ct))
            throw new DomainException("شهر از فهرست درست انتخاب نشده است.");
        c.Update(r.Name, r.NationalId, r.EconomicCode, r.RegistrationNo, r.CityId, r.Address, r.PostalCode, r.Phone, r.InvoiceNote);
        await db.SaveChangesAsync(ct);
    }

    public Task<CompanyLogo?> GetLogoAsync(CancellationToken ct) => db.GetCompanyLogoAsync(ct);

    public async Task SetLogoAsync(string fileName, byte[] content, CancellationToken ct)
    {
        access.Demand(BaseDataPermissions.Company);
        if (!CompanyProfile.LogoTypes.TryGetValue(Path.GetExtension(fileName), out var type)) throw new DomainException("نشان شرکت باید عکس PNG، JPG یا WebP باشد.");
        if (content.Length is 0 or > CompanyProfile.MaxLogoBytes) throw new DomainException("حجم نشان شرکت حداکثر ۵۱۲ کیلوبایت است.");
        if (!await db.CompanyProfiles.AnyAsync(ct)) throw new DomainException("اول مشخصات شرکت را ذخیره کنید، بعد نشان را بگذارید.");
        await db.SaveCompanyLogoAsync(new CompanyLogo { ContentType = type, Content = content }, ct);
    }

    public Task RemoveLogoAsync(CancellationToken ct)
    {
        access.Demand(BaseDataPermissions.Company);
        return db.SaveCompanyLogoAsync(null, ct);
    }

    /// <summary>مشخصات خود شرکت برای چاپ؛ اگر ثبت نشده باشد فقط نام داده‌شده (از کاتالوگ شرکت‌ها).</summary>
    public async Task<PrintParty> SelfAsync(string fallbackName, CancellationToken ct) =>
        await GetAsync(ct) is not { } c
            ? new PrintParty(fallbackName, null, null, null, null, null, null)
            : new PrintParty(c.Name!, c.NationalId, c.EconomicCode, c.RegistrationNo, Line(await CityAsync(c.CityId, ct), c.Address), c.PostalCode, c.Phone);

    /// <summary>
    /// مشخصات یک شخص برای چاپ روی فرم. مجوز جدا ندارد: فقط بعد از خواندن خود فرم (که مجوز و محدوده‌اش کنترل شده) صدا زده شود.
    /// </summary>
    public async Task<PrintParty?> PersonAsync(int personId, CancellationToken ct)
    {
        var p = await db.Persons.AsNoTracking().Where(x => x.Id == personId).Select(x => new
        {
            x.DisplayName, x.NationalId, x.ForeignNationalCode, x.EconomicCode, x.RegistrationNo, x.Phone, x.Mobile,
            Address = x.Addresses.OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id).Select(a => new { a.ProvinceId, a.CityId, a.Address, a.PostalCode, a.Phone }).FirstOrDefault(),
        }).FirstOrDefaultAsync(ct);
        if (p is null) return null;
        var place = await CityAsync(p.Address?.CityId ?? p.Address?.ProvinceId, ct);
        return new PrintParty(p.DisplayName, p.NationalId ?? p.ForeignNationalCode, p.EconomicCode, p.RegistrationNo, Line(place, p.Address?.Address),
            p.Address?.PostalCode, p.Address?.Phone ?? p.Phone ?? p.Mobile);
    }

    /// <summary>«استان، شهر» (یا فقط استان).</summary>
    private async Task<string?> CityAsync(int? id, CancellationToken ct)
    {
        if (id is null) return null;
        var city = await db.LookupItems.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Title, i.ParentId }).FirstOrDefaultAsync(ct);
        if (city?.ParentId is not int parent) return city?.Title;
        var province = await db.LookupItems.AsNoTracking().Where(i => i.Id == parent).Select(i => i.Title).FirstOrDefaultAsync(ct);
        return province is null || province == city.Title ? city.Title : $"{province}، {city.Title}";
    }

    private static string? Line(params string?[] parts) =>
        parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() is { Count: > 0 } list ? string.Join("، ", list) : null;
}
