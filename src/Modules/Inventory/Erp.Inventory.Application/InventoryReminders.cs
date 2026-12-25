using Erp.Inventory.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>رسید و حواله فاکتورنشده قدیمی‌تر از یک هفته، کالاهای زیر نقطه سفارش و ماه‌های نیازمند محاسبه دوباره بهای تمام‌شده.</summary>
public class InventoryReminders(IInventoryDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Uninvoiced = "inv.uninvoiced", Costing = "inv.costing", Reorder = "inv.reorder", Expiry = "inv.expiry";

    private bool CanSeeReorder => access.Has(InventoryPermissions.Reports) && access.WarehouseIds() is null;

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(InventoryPermissions.Reports)) yield return new(Uninvoiced, "رسید و حواله فاکتورنشده");
            if (CanSeeReorder) yield return new(Reorder, "کالاهای زیر نقطه سفارش");
            if (access.Has(InventoryPermissions.LotView)) yield return new(Expiry, "سری‌های منقضی یا نزدیک انقضا");
            if (access.Has(InventoryPermissions.Costing)) yield return new(Costing, "ماه‌های نیازمند محاسبه دوباره بهای تمام‌شده");
        }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var result = new List<Reminder>();
        if (access.Has(InventoryPermissions.Reports))
        {
            var weekAgo = DateOnly.FromDateTime(clock.GetLocalNow().DateTime).AddDays(-7);
            var allowed = access.WarehouseIds();
            var old = await db.StockDocs.Where(d => InventoryReportService.Invoiceable.Contains(d.DocType) && d.DocDate <= weekAgo
                    && (allowed == null || allowed.Contains(d.WarehouseId)))
                .Select(d => new { d.Id, LineIds = d.Lines.Select(l => l.Id).ToList() }).ToListAsync(ct);
            if (old.Count > 0)
            {
                var links = await db.InvoiceLinksAsync(old.SelectMany(d => d.LineIds).ToList(), ct);
                var count = old.Count(d => d.LineIds.Any(id => !links.ContainsKey(id)));
                if (count > 0)
                    result.Add(new Reminder(Uninvoiced, $"{count} رسید یا حواله انبار بیش از یک هفته است فاکتور نشده است.",
                        "/inventory/reports?type=uninvoiced", true));
            }
        }
        if (CanSeeReorder && await InventoryReportService.BelowMinAsync(db, ct) is { Count: > 0 } below)
            result.Add(new Reminder(Reorder, $"موجودی {below.Count} کالا به نقطه سفارش رسیده یا کمتر است.", "/inventory/reports?type=reorder", true));
        if (access.Has(InventoryPermissions.LotView))
        {
            var (expired, expiring) = await LotService.AlertsAsync(db, access.WarehouseIds(), DateOnly.FromDateTime(clock.GetLocalNow().DateTime), ct);
            if (expired > 0) result.Add(new Reminder(Expiry, $"{expired} سری ساخت با موجودی منقضی شده است.", "/inventory/lots?show=expired", true));
            if (expiring > 0) result.Add(new Reminder(Expiry, $"{expiring} سری ساخت نزدیک انقضاست.", "/inventory/lots?show=expiring", true));
        }
        if (access.Has(InventoryPermissions.Costing) && await db.CostRuns.CountAsync(r => r.Status == CostRunStatus.Stale, ct) is > 0 and var stale)
            result.Add(new Reminder(Costing, $"بهای تمام‌شده {stale} ماه بعد از تغییر سندها نیازمند محاسبه دوباره است.", "/inventory/costing", true));
        return result;
    }
}
