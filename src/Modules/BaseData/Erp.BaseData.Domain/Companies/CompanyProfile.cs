using Erp.BaseData.Domain.Persons;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Validation;

namespace Erp.BaseData.Domain.Companies;

/// <summary>مشخصات خود شرکت (base.CompanyProfile، یک ردیف) برای سربرگ فرم‌های چاپی و مشخصات فروشنده در فاکتور.</summary>
public class CompanyProfile : Entity<int>
{
    public const int TheId = 1;
    public const int MaxLogoBytes = 512 * 1024;

    /// <summary>نوع‌های مجاز نشان شرکت؛ SVG چون می‌تواند اسکریپت داشته باشد نیست.</summary>
    public static readonly IReadOnlyDictionary<string, string> LogoTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
    };

    private CompanyProfile() { } // EF

    public CompanyProfile(string name) => (Id, Name) = (TheId, name);

    public string Name { get; private set; } = null!;
    public string? NationalId { get; private set; }
    public string? EconomicCode { get; private set; }
    public string? RegistrationNo { get; private set; }
    public int? CityId { get; private set; }
    public string? Address { get; private set; }
    public string? PostalCode { get; private set; }
    public string? Phone { get; private set; }
    public string? InvoiceNote { get; private set; }

    public void Update(string? name, string? nationalId, string? economicCode, string? registrationNo, int? cityId, string? address,
        string? postalCode, string? phone, string? invoiceNote)
    {
        Name = Max(Person.Required(name, "نام شرکت"), "نام شرکت", 200)!;
        // فروشنده می‌تواند شخص حقیقی هم باشد: کد ملی ۱۰ رقم، شناسه ملی ۱۱ رقم
        NationalId = Person.Checked(IranianIds.Digits(nationalId).Length == 10 ? IdKind.NationalCode : IdKind.LegalNationalId, nationalId);
        EconomicCode = Person.Checked(IdKind.EconomicCode, economicCode);
        RegistrationNo = Max(Person.Text(registrationNo), "شماره ثبت", 20);
        CityId = cityId;
        Address = Max(Person.Text(address), "نشانی", 500);
        PostalCode = Person.Checked(IdKind.PostalCode, postalCode);
        Phone = Person.Checked(IdKind.Phone, phone);
        InvoiceNote = Max(Person.Text(invoiceNote), "متن پایین فاکتور", 500);
    }

    private static string? Max(string? value, string label, int max) =>
        value is null || value.Length <= max ? value : throw new DomainException($"{label} حداکثر {max} نویسه است.");
}
