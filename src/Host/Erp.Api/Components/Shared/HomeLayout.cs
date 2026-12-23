namespace Erp.Api.Components.Shared;

/// <summary>چیدمان صفحه نخست هر کاربر (ترجیح «/home/layout»): فرم‌های دسترسی سریع به ترتیب دلخواه و بخش‌های پنهان.</summary>
public sealed class HomeLayout
{
    public const string PrefKey = "/home/layout";

    /// <summary>شاخص‌ها با کلید خودشان («kpi:cash») پنهان می‌شوند.</summary>
    public const string Vouchers = "vouchers", Tasks = "tasks", Recent = "recent", TrendIncome = "trend:income", TrendCash = "trend:cash";
    public static string Kpi(string key) => $"kpi:{key}";

    private static readonly string[] DefaultQuick =
        ["/vouchers/new", "/treasury/receipts/new", "/treasury/payments/new", "/expenses/new", "/persons/new", "/reports/trial-balance", "/reports/review", "/treasury/reports/balances"];

    public List<string> Quick { get; set; } = [.. DefaultQuick];
    public List<string> Hidden { get; set; } = [];

    public bool Shows(string part) => !Hidden.Contains(part);

    /// <summary>فقط فرم‌هایی که هنوز هستند و کاربر مجوز بازکردنشان را دارد.</summary>
    public List<AppForms.Item> QuickForms(Erp.SharedKernel.Security.IAccessControl access) =>
        Quick.Select(u => AppForms.All.FirstOrDefault(f => f.Url == u)).OfType<AppForms.Item>().Where(f => AppMenu.CanOpen(access, f.Url)).ToList();

    public static async Task<HomeLayout> LoadAsync(UserPrefs prefs)
    {
        if (await prefs.GetAsync(PrefKey) is not { } json) return new();
        try { return System.Text.Json.JsonSerializer.Deserialize<HomeLayout>(json) ?? new(); }
        catch (System.Text.Json.JsonException) { return new(); }
    }

    public Task SaveAsync(UserPrefs prefs) => prefs.SetAsync(PrefKey, System.Text.Json.JsonSerializer.Serialize(this));

    public HomeLayout Copy() => new() { Quick = [.. Quick], Hidden = [.. Hidden] };
}
