namespace Erp.Api.Components.Shared.Help;

/// <summary>راهنمای یک صفحه (F1).</summary>
/// <param name="Url">مسیر صفحه؛ صفحه یک رکورد (‎/sales/12) راهنمای ‎/sales/new را دارد.</param>
/// <param name="What">این صفحه برای چیست، در یکی دو جمله.</param>
/// <param name="Steps">قدم‌های کار به ترتیب.</param>
/// <param name="Notes">قاعده‌ها، اثر حسابداری و خطاهای رایج با راه حلشان.</param>
/// <param name="See">صفحه‌های مرتبط (فقط آن‌هایی که کاربر مجوزش را دارد نشان داده می‌شود).</param>
/// <param name="Lines">فرم جدول ردیف دارد؛ کلیدهای ورود ردیف هم نشان داده شود.</param>
public sealed record HelpTopic(string Url, string Title, string What, string[]? Steps = null, string[]? Notes = null, string[]? See = null, bool Lines = false);

/// <summary>
/// راهنمای همه صفحه‌ها. متن‌ها کنار ماژول‌ها در فایل‌های HelpTopics.*.cs است؛ هر صفحه تازه یک راهنما بگیرد و با عوض شدن
/// قاعده یک فرم، متنش هم عوض شود.
/// </summary>
public static partial class HelpTopics
{
    public static readonly IReadOnlyList<HelpTopic> All;

    // ترتیب مقداردهی فیلدها بین فایل‌های یک کلاس partial معلوم نیست؛ سازنده ایستا بعد از همه اجرا می‌شود
    static HelpTopics() => All = [.. General, .. Trade, .. Stock, .. ProductionAndCost, .. People, .. Finance, .. TreasuryTopics, .. CompanyForms, .. Processes, .. CompanyReports, .. Admin];

    /// <summary>صفحه‌هایی که فقط با یک رکورد باز می‌شوند (آدرس مستقیم ندارند).</summary>
    public static readonly string[] RecordPages = ["/payroll/runs/new", "/payroll/runs/new/payslips", "/detail-types/new", "/treasury/cheque-ops/new", "/print", "/forms/new/design", "/f", "/tasks/new", "/inventory/lots/new", "/processes/new/design", "/processes/runs/new", "/report-builder/new/design", "/r"];

    /// <summary>راهنمای صفحه با طولانی‌ترین مسیر منطبق؛ null اگر صفحه راهنما ندارد.</summary>
    public static HelpTopic? Find(string? path)
    {
        var parts = (path ?? "").Split('?', '#')[0].Trim('/').Split('/').Select(p => p.Length > 0 && p.All(char.IsAsciiDigit) ? "new" : p);
        var url = "/" + string.Join('/', parts);
        return All.Where(t => url == t.Url || t.Url != "/" && url.StartsWith(t.Url + "/", StringComparison.Ordinal)).MaxBy(t => t.Url.Length);
    }

    public static IEnumerable<HelpTopic> Search(string term) =>
        All.Where(t => t.Title.Contains(term) || t.What.Contains(term) || Any(t.Steps, term) || Any(t.Notes, term))
            .OrderByDescending(t => t.Title.Contains(term));

    private static bool Any(string[]? texts, string term) => texts?.Any(x => x.Contains(term)) == true;
}
