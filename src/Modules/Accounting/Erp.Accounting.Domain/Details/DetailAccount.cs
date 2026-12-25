using Erp.Costing.Contracts;
using Erp.SharedKernel.Text;
using Erp.SharedKernel.Domain;

namespace Erp.Accounting.Domain.Details;

/// <summary>
/// تفصیلی شناور (fin.DetailAccounts). به هیچ معینی نچسبیده؛ قاعده هر معین تعیین می‌کند کجا مجاز است.
/// تفصیلی‌های یک شخص در نقش‌های مختلف (مشتری، تأمین‌کننده، کارمند) با <see cref="PersonId"/> به هم وصل‌اند.
/// </summary>
public class DetailAccount : AggregateRoot<int>
{
    private DetailAccount() { } // EF

    public DetailAccount(DetailType type, string code, string title,
        int? personId = null, string? sourceModule = null, long? sourceEntityId = null)
    {
        if (!type.IsActive)
            throw new DomainException($"نوع تفصیلی «{type.Title}» غیرفعال است.");
        code = code.Trim();
        if (!type.IsInRange(code))
            throw new DomainException($"کد {code} خارج از بازه «{type.Title}» ({type.CodeFrom} تا {type.CodeTo}) است.");
        if (string.IsNullOrWhiteSpace(title))
            throw new DomainException("عنوان تفصیلی الزامی است.");
        if (type.OwnerModule == OwnerModules.Persons && personId is null)
            throw new DomainException($"تفصیلی «{type.Title}» فقط برای یک شخص ساخته می‌شود.");
        if (type.OwnerModule is OwnerModules.CostFactors or OwnerModules.CostCenters && sourceEntityId is null)
            throw new DomainException($"تفصیلی «{type.Title}» فقط از اطلاعات پایه بهای تمام‌شده ساخته می‌شود.");

        DetailTypeId = type.Id;
        Code = code;
        Title = PersianText.Normalize(title);
        PersonId = personId;
        SourceModule = sourceModule ?? type.OwnerModule;
        SourceEntityId = sourceEntityId;
    }

    public short DetailTypeId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public int? PersonId { get; private set; }
    public string? SourceModule { get; private set; }
    public long? SourceEntityId { get; private set; }
    public bool IsActive { get; private set; } = true;

    /// <summary>برای عامل هزینه: ماهیت (فقط در معین‌های کلِ همان ماهیت ثبت می‌شود).</summary>
    public CostNature? CostNature { get; private set; }

    /// <summary>برای مرکز هزینه: وظیفه (فقط در معین‌های همان وظیفه ثبت می‌شود).</summary>
    public CostFunction? CostFunction { get; private set; }

    public void SetCostDimensions(CostNature? nature, CostFunction? function)
    {
        CostNature = nature;
        CostFunction = function;
    }

    /// <summary>صندوق یا حساب بانکی ارزی: هر ردیف سند باید مبلغ همین ارز را داشته باشد؛ خالی = ریالی.</summary>
    public short? CurrencyId { get; private set; }

    /// <param name="used">گردش دارد؛ ارزش دیگر عوض نمی‌شود.</param>
    public void SetCurrency(short? currencyId, bool used)
    {
        if (currencyId == CurrencyId) return;
        if (used) throw new DomainException($"«{Title}» در سند استفاده شده است و ارزش عوض نمی‌شود؛ یک صندوق یا حساب تازه تعریف کنید.");
        CurrencyId = currencyId;
    }

    public void Rename(string title) =>
        Title = string.IsNullOrWhiteSpace(title) ? throw new DomainException("عنوان الزامی است.") : PersianText.Normalize(title);

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
