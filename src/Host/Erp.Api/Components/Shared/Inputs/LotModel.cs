using Erp.Inventory.Application;
using Erp.Inventory.Contracts;

namespace Erp.Api.Components.Shared.Inputs;

/// <summary>یک سری ساخت در ردیف فرم (LotRows)؛ در پیش‌نویس ذخیره می‌شود.</summary>
public sealed class LotModel
{
    public int? LotId { get; set; }
    public string? LotNo { get; set; }
    public string? ProductionDate { get; set; }
    public string? ExpiryDate { get; set; }
    /// <summary>فقط وقتی ردیف چند سری دارد؛ تک‌سری همه مقدار ردیف است.</summary>
    public decimal? Quantity { get; set; }

    public static bool Has(ItemDto? item) => item is { LotTracking: not LotTracking.None };

    public static List<LotModel> From(IReadOnlyCollection<LineLotDto> lots) =>
        lots.Select(l => new LotModel { LotId = l.LotId, LotNo = l.LotNo, ProductionDate = l.ProductionDate, ExpiryDate = l.ExpiryDate, Quantity = lots.Count == 1 ? null : l.Quantity }).ToList();

    /// <param name="inbound">ورود: با شماره و تاریخ (سری تازه خودکار ساخته می‌شود)؛ خروج: سری موجود.</param>
    /// <returns>null = خودکار (نزدیک‌ترین انقضا).</returns>
    public static List<LotInput>? Inputs(IReadOnlyCollection<LotModel> lots, bool inbound)
    {
        var list = lots.Where(l => l.LotId is not null || !string.IsNullOrWhiteSpace(l.LotNo) || inbound && (l.ProductionDate ?? l.ExpiryDate) is not null).ToList();
        return list.Count == 0 ? null
            : list.Select(l => inbound ? new LotInput(l.LotNo, list.Count == 1 ? null : l.Quantity, l.ProductionDate, l.ExpiryDate) : new LotInput(l.LotNo, list.Count == 1 ? null : l.Quantity, LotId: l.LotId)).ToList();
    }

    public static string Text(LineLotDto l) => $"سری {l.LotNo}{(l.ExpiryDate is null ? "" : $"، انقضا {l.ExpiryDate}")}";
}
