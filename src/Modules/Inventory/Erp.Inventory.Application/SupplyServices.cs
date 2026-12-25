using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>وضعیت تأمین یک کالا در یک انبار (یا همه).</summary>
/// <param name="Reserved">مانده سفارش‌های فروش باز با رزرو.</param>
/// <param name="OnOrder">در راه: مانده سفارش‌های خرید و دستورهای تولید باز.</param>
/// <param name="Held">سری منقضی، قرنطینه یا مسدود.</param>
public sealed record AvailabilityDto(int ItemId, decimal OnHand, decimal Reserved, decimal OnOrder, decimal Held = 0)
{
    /// <summary>قابل فروش؛ منفی = کسری برای سفارش‌های موجود.</summary>
    public decimal Available => OnHand - Reserved - Held;
}

/// <summary>ردیف مانده‌دار سفارش برای پر کردن حواله فروش یا رسید خرید.</summary>
public sealed record OpenOrderLineDto(long LineId, long OrderId, int OrderNo, string OrderDate, string? DeliveryDate, int PartyId, string PartyName, int? WarehouseId, short RowNo,
    int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, decimal Done, decimal Remaining, string? Description);

/// <summary>موجودی قابل فروش و واحدهای فرعی.</summary>
public class SupplyService(IInventoryDbContext db, IAccessControl access, TimeProvider clock) : IItemPacks
{
    public async Task DemandAsync(IReadOnlyList<(int ItemId, decimal Quantity, PackInput? Pack)> lines, CancellationToken ct)
    {
        var ids = lines.Where(l => l.Pack is not null).Select(l => l.ItemId).Distinct().ToList();
        if (ids.Count == 0) return;
        var items = await db.Items.AsNoTracking().Include(i => i.Packs).Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i] is not { Pack: { } pack } l) continue;
            if (pack.Quantity <= 0) throw new DomainException($"ردیف {i + 1}: مقدار باید بزرگتر از صفر باشد.");
            var item = items.GetValueOrDefault(l.ItemId) ?? throw new DomainException($"ردیف {i + 1}: کالا پیدا نشد.");
            var factor = item.Packs.FirstOrDefault(p => p.UnitId == pack.UnitId)?.Factor ?? throw new DomainException($"ردیف {i + 1}: «{item.Title}» این واحد فرعی را ندارد؛ شاید همین الان از تعریف کالا برداشته شده است.");
            if (Math.Round(pack.Quantity * factor, 6) != Math.Round(l.Quantity, 6))
                throw new DomainException($"ردیف {i + 1}: مقدار «{item.Title}» با ضریب واحد فرعی ({factor:0.######}) نمی‌خواند؛ مقدار را دوباره بنویسید.");
        }
    }

    /// <summary>موجودی، رزرو و در راه کالاها در یک انبار (خالی = جمع انبارهای مجاز).</summary>
    /// <param name="exceptOrderId">سفارش فروشی که خودش در حال اصلاح است.</param>
    public async Task<Dictionary<int, AvailabilityDto>> AvailabilityAsync(IReadOnlyCollection<int> itemIds, int? warehouseId, long? exceptOrderId, CancellationToken ct)
    {
        access.DemandAny(InventoryPermissions.Kardex, "sls.order.view", "pur.order.view"); // فرم سفارش هم موجودی را نشان می‌دهد
        if (warehouseId is int wh) access.DemandScope(ScopeKind.Warehouse, wh);
        var allowed = access.WarehouseIds();
        var ids = itemIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var stock = await db.StockDocs.AsNoTracking().Where(d => (warehouseId == null || d.WarehouseId == warehouseId) && (allowed == null || allowed.Contains(d.WarehouseId)))
            .SelectMany(d => d.Lines.Where(l => ids.Contains(l.ItemId)).Select(l => new { l.ItemId, Qty = (byte)d.DocType < 10 ? l.Quantity : -l.Quantity }))
            .GroupBy(x => x.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Qty) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var reserved = await db.SalesOrderLines.Where(l => l.Reserve && l.IsGoods && l.Remaining > 0 && ids.Contains(l.ItemId) && l.OrderId != (exceptOrderId ?? 0) && (warehouseId == null || l.WarehouseId == warehouseId))
            .Where(l => allowed == null || allowed.Contains(l.WarehouseId!.Value)).GroupBy(l => l.ItemId).Select(g => new { g.Key, Qty = g.Sum(l => l.Remaining) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var coming = await db.PurchaseOrderLines.Where(l => l.Remaining > 0 && ids.Contains(l.ItemId) && (warehouseId == null || l.WarehouseId == warehouseId))
            .Where(l => allowed == null || allowed.Contains(l.WarehouseId!.Value)).GroupBy(l => l.ItemId).Select(g => new { g.Key, Qty = g.Sum(l => l.Remaining) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        foreach (var w in await db.IncomingProduction.Where(l => ids.Contains(l.ItemId) && (warehouseId == null || l.WarehouseId == warehouseId) && (allowed == null || allowed.Contains(l.WarehouseId))).GroupBy(l => l.ItemId).Select(g => new { g.Key, Qty = g.Sum(l => l.Remaining) }).ToListAsync(ct))
            coming[w.Key] = coming.GetValueOrDefault(w.Key) + w.Qty;
        var held = (await StockLots.HeldAsync(db, ids, DateOnly.FromDateTime(clock.GetLocalNow().DateTime), ct))
            .Where(h => (warehouseId is null || h.Key.WarehouseId == warehouseId) && (allowed is null || allowed.Contains(h.Key.WarehouseId))).GroupBy(h => h.Key.ItemId).ToDictionary(g => g.Key, g => g.Sum(h => h.Value));
        return ids.ToDictionary(id => id, id => new AvailabilityDto(id, stock.GetValueOrDefault(id), reserved.GetValueOrDefault(id), coming.GetValueOrDefault(id), held.GetValueOrDefault(id)));
    }
}
