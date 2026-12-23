using Erp.Costing.Application;
using Erp.Inventory.Application;

namespace Erp.Api.Components.Shared.Excel;

/// <summary>پیدا کردن کالا، عامل و مرکز هزینه از متن سلول چسبانده‌شده؛ پیدا نشدن = خطای همان ردیف.</summary>
public static class PasteLookup
{
    public static ItemDto Item(IEnumerable<ItemDto> items, string? text)
    {
        if (text is null) throw new FormatException("کد یا نام کالا خالی است.");
        var list = items.ToList();
        return PasteText.Find(list, text, i => i.Code, i => i.Title) ?? list.FirstOrDefault(i => i.Barcode == text)
            ?? throw new FormatException($"«{text}» در فهرست کالا و خدمات این فرم پیدا نشد.");
    }

    public static CostFactorDto Factor(IEnumerable<CostFactorDto> factors, string? text) =>
        text is null ? throw new FormatException("عامل هزینه خالی است.")
        : PasteText.Find(factors.Where(f => f.IsActive), text, f => f.Code, f => f.Title) ?? throw new FormatException($"عامل هزینه «{text}» پیدا نشد.");

    public static CostCenterListItemDto Center(IEnumerable<CostCenterListItemDto> centers, string text) =>
        PasteText.Find(centers.Where(c => c.IsActive), text, c => c.Code, c => c.Title) ?? throw new FormatException($"مرکز هزینه «{text}» پیدا نشد.");

    public static decimal Positive(ExcelRow row, string header) =>
        row.Number(header) is { } v and > 0 ? v : throw new FormatException($"{header} باید بزرگ‌تر از صفر باشد.");
}
