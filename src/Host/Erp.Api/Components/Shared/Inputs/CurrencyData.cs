using Erp.Accounting.Application.Currencies;
using Erp.Accounting.Contracts;
using Erp.Api.Components.Shared.Excel;

namespace Erp.Api.Components.Shared.Inputs;

/// <summary>ارزها و آخرین نرخ هر کدام تا یک تاریخ، برای فرم‌های ارزی.</summary>
public sealed record CurrencyData(IReadOnlyList<CurrencyInfo> List, IReadOnlyDictionary<short, decimal> Rates)
{
    public static readonly CurrencyData Empty = new([], new Dictionary<short, decimal>());

    public static async Task<CurrencyData> LoadAsync(Backend backend, string? date) => new(
        (await backend.Run<CurrencyService, IReadOnlyList<CurrencyInfo>>(s => s.ListAsync(default))).Value ?? [],
        (await backend.Run<CurrencyService, Dictionary<short, decimal>>(s => s.RatesOnAsync(date, default))).Value ?? []);

    public string Title(short? id) => id is null ? "ریال" : List.FirstOrDefault(c => c.Id == id)?.Title ?? "ارز";
    /// <summary>ستون‌های اختیاری «ارز»، «مبلغ ارزی» و «نرخ ارز» یک سطر اکسل؛ نرخ خالی از تقسیم مبلغ ریالی به دست می‌آید.</summary>
    public (CurrencyInfo Currency, decimal Amount, decimal Rate)? FromRow(ExcelRow row, decimal rials)
    {
        if (row.Text("ارز") is not { } text || text is "ریال" or "IRR") return null;
        var currency = List.FirstOrDefault(c => string.Equals(c.Code, text, StringComparison.OrdinalIgnoreCase) || c.Title == text) ?? throw new FormatException($"ارز «{text}» تعریف نشده است.");
        var amount = PasteLookup.Positive(row, "مبلغ ارزی");
        return (currency, amount, row.Number("نرخ ارز") ?? Math.Round(rials / amount, 6));
    }

    public decimal Rate(short? id) => id is short c ? Rates.GetValueOrDefault(c) : 0;
}
