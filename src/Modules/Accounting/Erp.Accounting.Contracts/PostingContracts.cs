namespace Erp.Accounting.Contracts;

/// <summary>تفصیلی‌ای که سند منبع می‌شناسد؛ حسابداری آن را به حساب تفصیلی تبدیل می‌کند.</summary>
public enum PostingDetailKind : byte
{
    /// <summary>شخص (base.Persons): تفصیلی مشترک شخص یا تفصیلی کارکنان، هر کدام که معین بپذیرد.</summary>
    Person = 1,
    /// <summary>عامل هزینه (cost.CostFactors).</summary>
    CostFactor = 2,
    /// <summary>مرکز هزینه (cost.CostCenters).</summary>
    CostCenter = 3,
    /// <summary>ماه سررسید؛ Id شماره ماه (۱ تا ۱۲).</summary>
    DueMonth = 4,
    /// <summary>صندوق (trs.CashBoxes).</summary>
    CashBox = 5,
    /// <summary>حساب بانکی (trs.BankAccounts).</summary>
    BankAccount = 6,
    /// <summary>تنخواه‌گردان (trs.ImprestFunds).</summary>
    Imprest = 7,
    /// <summary>پرونده خرید خارجی (pur.ImportFiles).</summary>
    ImportFile = 8,
    /// <summary>خود حساب تفصیلی (fin.DetailAccounts)، مثلاً صندوق یا حساب بانکی.</summary>
    DetailAccount = 9
}

public sealed record PostingDetail(PostingDetailKind Kind, long Id);

/// <summary>مبلغ ارزی ردیف؛ مبلغ ریالی را خود فرم می‌دهد.</summary>
public sealed record PostingCurrency(short CurrencyId, decimal Amount, decimal Rate);

/// <summary>
/// یک ردیف سند منبع با کلید ردیف الگو (مثلاً expense یا vat). مبلغ منفی در طرف مقابل الگو ثبت می‌شود؛
/// مبلغ صفر نادیده گرفته می‌شود. تفصیلی‌ها به ترتیب سطح‌های قاعده معین خودکار جا می‌گیرند.
/// </summary>
/// <param name="AccountId">معین ردیف وقتی ردیف الگو قاعده «source» دارد (فرم معین را تعیین می‌کند، مثلاً از نوع دریافت).</param>
public sealed record PostingLine(string LineKey, decimal Amount, IReadOnlyList<PostingDetail> Details, string? Description = null,
    int? AccountId = null, string? FollowUpNo = null, DateOnly? FollowUpDate = null, PostingCurrency? Currency = null);

/// <summary>درخواست صدور (یا صدور دوباره) سند حسابداری یک سند منبع.</summary>
public sealed record PostingRequest(
    string SourceModule,
    string DocType,
    long DocumentId,
    DateOnly Date,
    string Description,
    IReadOnlyList<PostingLine> Lines);

/// <summary>وضعیت سند حسابداری: 1 پیش‌نویس، 2 موقت، 3 دائم، 9 باطل.</summary>
public sealed record PostedVoucher(long VoucherId, short FiscalYearId, int TempNo, int? VoucherNo, byte Status)
{
    public bool IsPermanent => Status == 3;
}

/// <summary>
/// صدور سند خودکار از زیرسیستم‌ها. پیاده‌سازی در حسابداری است و با الگوی همان نوع سند (fin.PostingTemplates)
/// معین و طرف هر ردیف را تعیین می‌کند. همه متدها در تراکنش جاری (IUnitOfWork) اجرا می‌شوند.
/// </summary>
public interface IVoucherPosting
{
    /// <summary>صدور سند موقت؛ اگر سند منبع قبلاً سند داشته، همان سند با ردیف‌های تازه اصلاح می‌شود.</summary>
    Task<PostedVoucher> PostAsync(PostingRequest request, CancellationToken ct);

    /// <summary>حذف سند حسابداری سند منبع (سند دائم حذف نمی‌شود و خطا می‌دهد).</summary>
    Task UnpostAsync(string sourceModule, string docType, long documentId, CancellationToken ct);

    /// <summary>خطا اگر سند حسابداری این سند منبع دائم شده باشد (قبل از اصلاح یا حذف سند منبع).</summary>
    Task EnsureChangeableAsync(string sourceModule, string docType, long documentId, CancellationToken ct);

    /// <summary>سند حسابداری زنده چند سند منبع (شناسه سند منبع ← سند).</summary>
    Task<IReadOnlyDictionary<long, PostedVoucher>> FindAsync(string sourceModule, string docType,
        IReadOnlyCollection<long> documentIds, CancellationToken ct);
}

/// <summary>یک ردیف سند پیش‌نویس که فرم‌ساز یا فرایندساز می‌سازد: معین با کد، تفصیلی‌ها با کد یا موجودیت (خودشان در سطح درست می‌نشینند).</summary>
public sealed record VoucherDraftLine(string AccountCode, IReadOnlyList<PostingDetail> Details, IReadOnlyList<string> DetailCodes, decimal Debit, decimal Credit, string? Description);

/// <summary>
/// سند پیش‌نویس از امکانات توسعه‌پذیری (فرم و فرایند خود شرکت). همیشه پیش‌نویس و دستی است: در مانده‌ها اثری ندارد تا حسابدار موقتش کند.
/// مجوز کاربر کنترل نمی‌شود؛ کسی که طرح را منتشر کرده باید مجوز ثبت سند داشته باشد.
/// </summary>
public interface IVoucherDrafts
{
    /// <returns>شناسه و شماره موقت.</returns>
    Task<(long Id, int TempNo)> CreateAsync(DateOnly date, string description, IReadOnlyList<VoucherDraftLine> lines, CancellationToken ct);
}

/// <summary>موجودیت خزانه‌داری که تفصیلی حسابداری دارد.</summary>
public enum TreasuryDetailKind : byte
{
    CashBox = 1,
    BankAccount = 2,
    Imprest = 3
}

/// <summary>اگر سندی مانده صندوق، بانک یا تنخواه را منفی کند.</summary>
public enum FundPolicy : byte
{
    Allow = 1, // آزاد
    Warn = 2,  // هشدار و پرسش از کاربر
    Block = 3  // ممنوع
}

/// <summary>تنظیم منفی شدن هر صندوق/حساب/تنخواه؛ پیاده‌سازی در خزانه‌داری، مصرف در موتور سند (null = پیدا نشد).</summary>
public interface IFundPolicies
{
    Task<(string Title, FundPolicy Policy)?> GetAsync(TreasuryDetailKind kind, int id, CancellationToken ct);
}

/// <summary>
/// تفصیلی صندوق‌ها، حساب‌های بانکی و تنخواه‌گردان‌ها؛ پیاده‌سازی در حسابداری. تفصیلی در گروه همان نوع
/// (کلید سیستمی cash، bank، imprest) ساخته و با عنوان و وضعیت موجودیت هماهنگ می‌شود.
/// </summary>
public interface ITreasuryDetailLinks
{
    /// <summary>ساخت یا هماهنگ کردن تفصیلی؛ کد تفصیلی را برمی‌گرداند.</summary>
    /// <param name="currencyId">ارز صندوق یا حساب (خالی = ریالی)؛ بعد از اولین گردش عوض نمی‌شود.</param>
    Task<string> SyncAsync(TreasuryDetailKind kind, int id, string title, bool isActive, short? currencyId, CancellationToken ct);

    Task<bool> IsUsedAsync(TreasuryDetailKind kind, int id, CancellationToken ct);

    Task DeleteAsync(TreasuryDetailKind kind, int id, CancellationToken ct);

    /// <summary>کد تفصیلی همه موجودیت‌های یک نوع (شناسه ← کد).</summary>
    Task<IReadOnlyDictionary<int, string>> GetCodesAsync(TreasuryDetailKind kind, CancellationToken ct);

    /// <summary>
    /// مانده هر صندوق/حساب بانکی/تنخواه (شناسه ← مانده بدهکار) در معین وجه نقد همان نوع، از سندهای موقت و دائم
    /// تا تاریخ داده‌شده (خالی یعنی همه).
    /// </summary>
    Task<IReadOnlyDictionary<int, decimal>> GetBalancesAsync(TreasuryDetailKind kind, DateOnly? asOf, CancellationToken ct);

    /// <summary>مانده ارزی صندوق‌ها و حساب‌های ارزی (شناسه ← مانده به ارز خودشان).</summary>
    Task<IReadOnlyDictionary<int, decimal>> GetCurrencyBalancesAsync(TreasuryDetailKind kind, DateOnly? asOf, CancellationToken ct);

    /// <summary>حساب ارزی: مبلغ‌ها به ارز خودش (بی ردیف تسعیر). ردیف‌های سند (موقت و دائم، بجز اختتامیه) معین وجه نقد یک صندوق/حساب بانکی/تنخواه تا تاریخ (برای مغایرت بانکی).</summary>
    Task<IReadOnlyList<FundLedgerLine>> GetLedgerAsync(TreasuryDetailKind kind, int id, DateOnly? from, DateOnly to, CancellationToken ct);
}

/// <summary>یک ردیف دفتر حساب بانکی: بدهکار = واریز، بستانکار = برداشت (از دید دفاتر شرکت).</summary>
public sealed record FundLedgerLine(long LineId, long VoucherId, int TempNo, int? VoucherNo, DateOnly Date, string? Description,
    decimal Debit, decimal Credit, string? FollowUpNo);
