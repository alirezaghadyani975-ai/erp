using Erp.Inventory.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>رسید و حواله فاکتورنشده قدیمی‌تر از یک هفته و ماه‌های نیازمند محاسبه دوباره بهای تمام‌شده.</summary>
public class InventoryReminders(IInventoryDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Uninvoiced = "inv.uninvoiced", Costing = "inv.costing";

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(InventoryPermissions.Reports)) yield return new(Uninvoiced, "رسید و حواله فاکتورنشده");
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
        if (access.Has(InventoryPermissions.Costing) && await db.CostRuns.CountAsync(r => r.Status == CostRunStatus.Stale, ct) is > 0 and var stale)
            result.Add(new Reminder(Costing, $"بهای تمام‌شده {stale} ماه بعد از تغییر سندها نیازمند محاسبه دوباره است.", "/inventory/costing", true));
        return result;
    }
}
