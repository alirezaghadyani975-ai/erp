namespace Erp.Costing.Contracts;

/// <summary>ماهیت هزینه؛ هر ماهیت یک کل در گروه هزینه‌هاست (fin.Accounts.CostNature).</summary>
public enum CostNature : byte
{
    Payroll = 1,         // حقوق و دستمزد
    Depreciation = 2,    // استهلاک
    OtherOperating = 3,  // سایر هزینه‌های عملیاتی
    Finance = 4,         // هزینه‌های مالی (تأمین مالی)
    Personnel = 5        // هزینه کارکنان (رفاهی، غذا، پوشاک، بیمه تکمیلی، ...)
}

/// <summary>وظیفه هزینه؛ هر وظیفه یک معین زیر کل ماهیت است و نوع مرکز هزینه هم یکی از آن‌هاست.</summary>
public enum CostFunction : byte
{
    Production = 1,  // تولیدی
    Service = 2,     // خدماتی (پشتیبانی تولید)
    Admin = 3,       // اداری
    Selling = 4      // فروش و توزیع
}

/// <summary>رفتار هزینه نسبت به حجم فعالیت.</summary>
public enum CostBehavior : byte
{
    Fixed = 1,     // ثابت
    Variable = 2,  // متغیر
    Mixed = 3      // نیمه‌متغیر (با درصد جزء متغیر)
}

public enum CostDetailKind : byte
{
    Factor = 1,
    Center = 2
}

/// <summary>داده‌ای از عامل یا مرکز هزینه که تفصیلی حسابداری‌اش لازم دارد.</summary>
public sealed record CostDetailSnapshot(CostDetailKind Kind, int Id, string Title, bool IsActive,
    CostNature? Nature, CostFunction? Function);

/// <summary>
/// تفصیلی عوامل و مراکز هزینه را ماژول حسابداری پیاده می‌کند (ساخت، تغییر نام، فعال/غیرفعال، حذف).
/// ماهیت عامل و وظیفه مرکز روی تفصیلی نگه داشته می‌شود تا در ثبت سند کنترل شود.
/// </summary>
public interface ICostDetailLinks
{
    Task SyncAsync(CostDetailSnapshot item, CancellationToken ct);

    /// <summary>آیا تفصیلی این عامل/مرکز در سند حسابداری آمده است.</summary>
    Task<bool> IsUsedAsync(CostDetailKind kind, int id, CancellationToken ct);

    Task DeleteAsync(CostDetailKind kind, int id, CancellationToken ct);

    /// <summary>کد تفصیلی عامل‌ها یا مراکز (شناسه ← کد)؛ ids خالی یعنی همه.</summary>
    Task<IReadOnlyDictionary<int, string>> GetCodesAsync(CostDetailKind kind, IReadOnlyCollection<int>? ids, CancellationToken ct);
}

/// <summary>مبنای جذب سربار مرکز تولیدی (کد قلم جدول پایه «مبنای تسهیم و جذب»).</summary>
public enum AbsorptionBasis : byte
{
    ManHours = 1,      // نفر-ساعت واقعی گزارش تولید (labor_hour)
    MachineHours = 2,  // ماشین-ساعت واقعی (machine_hour)
    Quantity = 3       // مقدار تولید سالم (output_qty)
}

/// <summary>نرخ ساعتی دستمزد مستقیم که در یک ماه جذب می‌شود.</summary>
public enum LaborRateBasis : byte
{
    Payroll = 1,     // هزینه ÷ ساعت کارکرد حقوقی
    Presence = 2,    // هزینه ÷ ساعت حضور فیزیکی
    Production = 3   // هزینه ÷ ساعت ثبت‌شده در گزارش‌های تولید
}

public static class AbsorptionBases
{
    /// <summary>کد قلم جدول پایه ← مبنای جذب؛ قلم‌های دیگر مبنای جذب نیستند.</summary>
    public static AbsorptionBasis? FromCode(string? code) => code switch
    {
        "labor_hour" => AbsorptionBasis.ManHours,
        "machine_hour" => AbsorptionBasis.MachineHours,
        "output_qty" => AbsorptionBasis.Quantity,
        _ => null
    };

    public static string Title(this AbsorptionBasis basis) => basis switch
    {
        AbsorptionBasis.ManHours => "نفر-ساعت",
        AbsorptionBasis.MachineHours => "ماشین-ساعت",
        _ => "مقدار تولید"
    };

    public static string Title(this LaborRateBasis basis) => basis switch
    {
        LaborRateBasis.Payroll => "نرخ حقوقی",
        LaborRateBasis.Presence => "نرخ حضور فیزیکی",
        _ => "نرخ زمان تولید"
    };
}

/// <summary>ضایعات گزارش تولید؛ FullCost = نوع «مواد + دستمزد و سربار».</summary>
public sealed record AbsorbedScrap(int ItemId, decimal Quantity, bool FullCost);

/// <summary>دستمزد و سربار جذب‌شده یک گزارش تولید با محصول و ضایعاتش.</summary>
public sealed record ReportAbsorption(long ReportId, int ProductId, decimal Quantity, decimal Labor, decimal Overhead,
    IReadOnlyList<AbsorbedScrap> Scraps);

public sealed record AbsorptionResult(IReadOnlyDictionary<long, ReportAbsorption> Reports, IReadOnlyList<string> Warnings);

/// <summary>
/// جذب دستمزد و سربار گزارش‌های تولید یک ماه با نرخ‌های ذخیره‌شده (نرخ دستمزد انتخابی ماه و نرخ سربار ماه).
/// پیاده‌سازی در ماژول بهای تمام‌شده؛ محاسبه بهای تمام‌شده انبار صدا می‌زند.
/// </summary>
public interface IProductionAbsorption
{
    Task<AbsorptionResult> ForPeriodAsync(int fiscalPeriodId, IReadOnlyCollection<long> reportIds, CancellationToken ct);
}
