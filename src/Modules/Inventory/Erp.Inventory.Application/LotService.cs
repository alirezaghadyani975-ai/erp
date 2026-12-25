using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>سری قابل برداشت در یک انبار و تاریخ.</summary>
public sealed record LotOptionDto(int LotId, string LotNo, string? ProductionDate, string? ExpiryDate, LotStatus Status, bool Expired, decimal Available);

public enum LotFilter { InStock, Expiring, Expired, Held, All }

public sealed record LotStockDto(int WarehouseId, string Warehouse, decimal Quantity);

/// <param name="DaysLeft">روز مانده تا انقضا؛ منفی = منقضی.</param>
public sealed record LotDto(int Id, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, string LotNo, string? ProductionDate, string? ExpiryDate, int? DaysLeft, LotStatus Status, bool IsLegacy, string? Note,
    decimal Quantity, List<LotStockDto> Stock)
{
    public string StockText => string.Join("، ", Stock.Select(s => $"{s.Warehouse}: {s.Quantity:#,0.######}"));
}

public sealed record SaveLotRequest(string LotNo, string? ProductionDate, string? ExpiryDate, LotStatus Status, string? Note);

public sealed record LotMoveDto(string Date, StockDocType Type, long DocId, int DocNo, string Warehouse, string? Party, decimal In, decimal Out, decimal Balance);

/// <param name="ReportId">گزارش تولیدی که این سری را به سری دیگر وصل می‌کند.</param>
public sealed record LotLinkDto(int LotId, string ItemTitle, string LotNo, decimal Quantity, long ReportId);

/// <param name="Quantity">فروش منهای برگشت.</param>
public sealed record LotPartyDto(int PartyId, string Party, string ItemTitle, string LotNo, decimal Quantity, string FirstDate, string LastDate);

/// <param name="Customers">گیرندگان این سری و همه محصول‌هایی که با آن ساخته شده‌اند (فراخوان).</param>
public sealed record LotTraceDto(LotDto Lot, List<LotMoveDto> Moves, List<LotLinkDto> MadeFrom, List<LotLinkDto> UsedIn, List<LotPartyDto> Suppliers, List<LotPartyDto> Customers);

/// <summary>سری‌های ساخت: فهرست با موجودی و انقضا، اصلاح تاریخ و وضعیت، و ردیابی از تأمین‌کننده تا مشتری.</summary>
public class LotService(IInventoryDbContext db, IAccessControl access, TimeProvider clock, IUnitOfWork uow)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>سری‌های هر کالا که در این انبار و تاریخ قابل برداشت‌اند، به ترتیب پیشنهاد (نزدیک‌ترین انقضا).</summary>
    public async Task<Dictionary<int, List<LotOptionDto>>> OptionsAsync(IReadOnlyCollection<int> itemIds, int warehouseId, string date, long? exceptDocId, CancellationToken ct)
    {
        access.DemandAny(InventoryPermissions.IssueView, InventoryPermissions.TransferView, InventoryPermissions.LotView, "prd.report.view");
        access.DemandScope(ScopeKind.Warehouse, warehouseId);
        if (itemIds.Count == 0 || !PersianDate.TryParse(date, out var day)) return [];
        var available = await StockLots.AvailableAsync(db, itemIds, warehouseId, day, exceptDocId ?? 0, ct);
        var ids = available.Where(a => a.Value > 0).Select(a => a.Key).ToList();
        var lots = await db.Lots.AsNoTracking().Where(l => ids.Contains(l.Id)).ToListAsync(ct);
        return lots.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => StockLots.Fefo(g)
            .Select(l => new LotOptionDto(l.Id, l.LotNo, Text(l.ProductionDate), Text(l.ExpiryDate), l.Status, l.IsExpiredOn(day), available[l.Id])).ToList());
    }

    public async Task<List<LotDto>> ListAsync(string? term, LotFilter filter, int? itemId, int? warehouseId, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.LotView);
        if (warehouseId is int wh) access.DemandScope(ScopeKind.Warehouse, wh);
        var query = db.Lots.AsNoTracking();
        if (itemId is int item) query = query.Where(l => l.ItemId == item);
        term = PersianText.NormalizeOrNull(term);
        if (term is not null) query = query.Where(l => l.LotNo.Contains(term) || db.Items.Any(i => i.Id == l.ItemId && (i.Title.Contains(term) || i.Code.StartsWith(term))));
        if (filter == LotFilter.Held) query = query.Where(l => l.Status != LotStatus.Free);
        if (filter is LotFilter.Expiring or LotFilter.Expired) query = query.Where(l => l.ExpiryDate != null);
        if (filter == LotFilter.Expired) { var today = Today; query = query.Where(l => l.ExpiryDate < today); }
        var rows = await ToDtosAsync(await query.ToListAsync(ct), warehouseId, ct);
        if (filter != LotFilter.All || warehouseId is not null) rows = rows.Where(l => l.Quantity != 0).ToList();
        if (filter == LotFilter.Expiring)
        {
            var ids = rows.Select(l => l.ItemId).Distinct().ToList();
            var alerts = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.ExpiryAlertDays ?? Item.DefaultAlertDays, ct);
            rows = rows.Where(l => l.DaysLeft <= alerts[l.ItemId]).ToList();
        }
        return rows.OrderBy(l => l.DaysLeft ?? int.MaxValue).ThenBy(l => l.ItemCode).ThenBy(l => l.Id).ToList();
    }

    /// <summary>سری‌های دارای موجودی که منقضی شده یا به مهلت یادآوری کالا رسیده‌اند (یادآوری).</summary>
    internal static async Task<(int Expired, int Expiring)> AlertsAsync(IInventoryDbContext db, List<int>? warehouses, DateOnly today, CancellationToken ct)
    {
        var stock = await db.LotMoves.Where(m => m.ExpiryDate != null && (warehouses == null || warehouses.Contains(m.WarehouseId))).GroupBy(m => new { m.LotId, m.ItemId, m.ExpiryDate })
            .Select(g => new { g.Key.ItemId, Expiry = g.Key.ExpiryDate!.Value, Qty = g.Sum(m => m.Quantity) }).Where(x => x.Qty > 0).ToListAsync(ct);
        var alerts = await db.Items.Where(i => i.LotTracking == LotTracking.LotExpiry).ToDictionaryAsync(i => i.Id, i => i.ExpiryAlertDays ?? Item.DefaultAlertDays, ct);
        return (stock.Count(s => s.Expiry < today), stock.Count(s => s.Expiry >= today && s.Expiry.DayNumber - today.DayNumber <= alerts.GetValueOrDefault(s.ItemId, Item.DefaultAlertDays)));
    }

    /// <summary>اصلاح شماره، تاریخ‌ها و وضعیت سری؛ روی همه سندهای این سری اثر دارد (بها عوض نمی‌شود).</summary>
    public async Task UpdateAsync(int id, SaveLotRequest r, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.LotEdit);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("lots", ct);
        var lot = await db.Lots.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("سری ساخت پیدا نشد.");
        var item = await db.Items.AsNoTracking().FirstAsync(i => i.Id == lot.ItemId, ct);
        DateOnly? Date(string? v, string label) => string.IsNullOrWhiteSpace(v) ? null : PersianDate.TryParse(v, out var d) ? d : throw new DomainException($"{label} نامعتبر است.");
        lot.Update(r.LotNo, Date(r.ProductionDate, "تاریخ تولید"), Date(r.ExpiryDate, "تاریخ انقضا"), r.Status, r.Note);
        if (item.LotTracking == LotTracking.LotExpiry && lot.ExpiryDate is null && !lot.IsLegacy) throw new DomainException($"«{item.Title}» تاریخ انقضا لازم دارد.");
        if (await db.Lots.AnyAsync(l => l.Id != id && l.ItemId == lot.ItemId && l.LotNo == lot.LotNo, ct)) throw new DomainException($"سری «{lot.LotNo}» برای «{item.Title}» هست.");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>مسیر یک سری: گردش انبار، از چه ساخته شده، در چه مصرف شده، از چه کسی خریده و به چه کسانی رسیده است.</summary>
    public async Task<LotTraceDto> TraceAsync(int id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.LotView);
        var lot = await db.Lots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("سری ساخت پیدا نشد.");
        var allowed = access.WarehouseIds();
        var all = await db.LotMoves.Where(m => m.LotId == id).ToListAsync(ct);
        var shown = all.Where(m => allowed is null || allowed.Contains(m.WarehouseId)).OrderBy(m => m.DocDate).ThenBy(m => m.DocType.IsReceipt() ? 0 : 1).ThenBy(m => m.DocId).ToList();
        var warehouses = await db.Warehouses.ToDictionaryAsync(w => w.Id, w => w.Title, ct);

        const string production = "production";
        var born = all.Where(m => m.SourceModule == production && m.Quantity > 0).Select(m => m.SourceId!.Value).Distinct().ToList();
        var spent = all.Where(m => m.SourceModule == production && m.Quantity < 0).Select(m => m.SourceId!.Value).Distinct().ToList();
        var inputs = await db.LotMoves.Where(m => m.SourceModule == production && born.Contains(m.SourceId!.Value) && m.Quantity < 0).ToListAsync(ct);
        var outputs = await db.LotMoves.Where(m => m.SourceModule == production && spent.Contains(m.SourceId!.Value) && m.Quantity > 0).ToListAsync(ct);

        // همه سری‌های پایین‌دست (محصول محصول هم)، برای فهرست گیرندگان
        var reach = new HashSet<int> { id };
        for (var frontier = outputs.Select(m => m.LotId).Distinct().Where(reach.Add).ToList(); frontier.Count > 0;)
        {
            var current = frontier;
            var reports = await db.LotMoves.Where(m => current.Contains(m.LotId) && m.SourceModule == production && m.Quantity < 0).Select(m => m.SourceId!.Value).Distinct().ToListAsync(ct);
            frontier = (await db.LotMoves.Where(m => m.SourceModule == production && reports.Contains(m.SourceId!.Value) && m.Quantity > 0).Select(m => m.LotId).Distinct().ToListAsync(ct)).Where(reach.Add).ToList();
        }
        var lotIds = reach.ToList();
        var sold = await db.LotMoves.Where(m => lotIds.Contains(m.LotId) && (m.DocType == StockDocType.SalesIssue || m.DocType == StockDocType.SalesReturnReceipt)).ToListAsync(ct);
        var bought = all.Where(m => m.DocType is StockDocType.PurchaseReceipt or StockDocType.PurchaseReturnIssue).ToList();

        var partyIds = all.Concat(sold).Select(m => m.PartyId).OfType<int>().Distinct().ToList();
        var parties = await db.Parties.Where(p => partyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var itemIds = inputs.Concat(outputs).Concat(sold).Select(m => m.ItemId).Append(lot.ItemId).Distinct().ToList();
        var titles = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Title, ct);

        List<LotLinkDto> Links(List<LotMoveRef> moves) => moves.GroupBy(m => (m.LotId, m.SourceId)).Select(g => new LotLinkDto(g.Key.LotId, titles[g.First().ItemId], g.First().LotNo, Math.Abs(g.Sum(m => m.Quantity)), g.Key.SourceId!.Value)).ToList();
        List<LotPartyDto> Parties(IEnumerable<LotMoveRef> moves, int sign) => moves.GroupBy(m => (Party: m.PartyId!.Value, m.LotId))
            .Select(g => new LotPartyDto(g.Key.Party, parties.GetValueOrDefault(g.Key.Party, "?"), titles[g.First().ItemId], g.First().LotNo, sign * g.Sum(m => m.Quantity), PersianDate.ToPersian(g.Min(m => m.DocDate)), PersianDate.ToPersian(g.Max(m => m.DocDate))))
            .OrderBy(p => p.Party).ThenBy(p => p.LotNo).ToList();

        decimal balance = 0;
        return new LotTraceDto((await ToDtosAsync([lot], null, ct))[0],
            shown.Select(m => new LotMoveDto(PersianDate.ToPersian(m.DocDate), m.DocType, m.DocId, m.DocNo, warehouses.GetValueOrDefault(m.WarehouseId, "?"), m.PartyId is int p ? parties.GetValueOrDefault(p) : null,
                Math.Max(m.Quantity, 0), Math.Max(-m.Quantity, 0), balance += m.Quantity)).ToList(),
            Links(inputs), Links(outputs), Parties(bought, 1), Parties(sold, -1));
    }

    private async Task<List<LotDto>> ToDtosAsync(List<Lot> lots, int? warehouseId, CancellationToken ct)
    {
        var allowed = access.WarehouseIds();
        var ids = lots.Select(l => l.Id).ToList();
        var stock = (await db.LotMoves.Where(m => ids.Contains(m.LotId) && (warehouseId == null || m.WarehouseId == warehouseId) && (allowed == null || allowed.Contains(m.WarehouseId)))
            .GroupBy(m => new { m.LotId, m.WarehouseId }).Select(g => new { g.Key.LotId, g.Key.WarehouseId, Qty = g.Sum(m => m.Quantity) }).Where(x => x.Qty != 0).ToListAsync(ct)).ToLookup(x => x.LotId);
        var itemIds = lots.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => itemIds.Contains(i.Id)).Select(i => new { i.Id, i.Code, i.Title, Unit = db.Units.Where(u => u.Id == i.UnitId).Select(u => u.Title).FirstOrDefault() }).ToDictionaryAsync(i => i.Id, ct);
        var warehouses = await db.Warehouses.ToDictionaryAsync(w => w.Id, w => w.Title, ct);
        var today = Today;
        return lots.Select(l => new LotDto(l.Id, l.ItemId, items[l.ItemId].Code, items[l.ItemId].Title, items[l.ItemId].Unit ?? "", l.LotNo, Text(l.ProductionDate), Text(l.ExpiryDate),
            l.ExpiryDate is { } e ? e.DayNumber - today.DayNumber : null, l.Status, l.IsLegacy, l.Note, stock[l.Id].Sum(s => s.Qty),
            stock[l.Id].OrderBy(s => s.WarehouseId).Select(s => new LotStockDto(s.WarehouseId, warehouses.GetValueOrDefault(s.WarehouseId, "?"), s.Qty)).ToList())).ToList();
    }

    private static string? Text(DateOnly? d) => d is { } x ? PersianDate.ToPersian(x) : null;
}
