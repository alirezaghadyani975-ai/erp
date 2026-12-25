using Erp.Inventory.Contracts;
using Erp.Production.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Production.Application;

public sealed record SaveWorkOrderRequest(string Date, int BomId, decimal Quantity, string? StartDate, string DueDate, int OutputWarehouseId, string? Description, long? SalesOrderLineId = null);

/// <param name="Late">موعدش گذشته و کامل تولید نشده.</param>
public sealed record WorkOrderListItemDto(long Id, int DocNo, string Date, int ProductId, string Product, string Unit, string Bom, decimal Quantity, decimal Done, decimal Remaining, string? StartDate, string DueDate,
    WorkOrderStatus Status, bool Late, string? SalesOrder, string? Description)
{
    public decimal Percent => Quantity == 0 ? 0 : Math.Min(100, Math.Floor(Done / Quantity * 100));
}

/// <summary>ماده لازم برای مانده دستور.</summary>
/// <param name="InWarehouse">موجودی قابل مصرف در انبار برداشت.</param>
/// <param name="Elsewhere">موجودی انبارهای دیگر.</param>
/// <param name="Coming">در راه (سفارش خرید)، درخواست‌شده یا در دستور تولید دیگری.</param>
public sealed record WorkOrderMaterialDto(int ItemId, string ItemCode, string ItemTitle, string Unit, int WarehouseId, string Warehouse, decimal Required, decimal InWarehouse, decimal Elsewhere, decimal Coming, bool CanPurchase, bool HasBom)
{
    /// <summary>کمبود همین حالا در انبار برداشت.</summary>
    public decimal Short => Math.Max(0, Required - InWarehouse);
    /// <summary>کمبودی که با موجودی انبارهای دیگر و در راه هم پوشیده نمی‌شود.</summary>
    public decimal ToBuy => Math.Max(0, Required - InWarehouse - Elsewhere - Coming);
}

public sealed record WorkOrderOperationDto(int CenterId, string Center, decimal ManHours, decimal MachineHours);

public sealed record WorkOrderReportDto(long Id, int DocNo, string Date, decimal Quantity);

public sealed record WorkOrderDto(long Id, int DocNo, string Date, int ProductId, string ProductCode, string Product, string Unit, int BomId, string Bom, decimal Quantity, decimal Done, decimal Remaining, string? StartDate, string DueDate,
    int OutputWarehouseId, string Warehouse, WorkOrderStatus Status, bool Late, string? CloseReason, string? Description, long? SalesOrderId, int? SalesOrderNo,
    List<WorkOrderMaterialDto> Materials, List<WorkOrderOperationDto> Operations, List<WorkOrderReportDto> Reports);

/// <param name="OutputWarehouseId">انبار محصول در خود فرمول.</param>
public sealed record WorkOrderPreviewDto(int OutputWarehouseId, List<WorkOrderMaterialDto> Materials);

/// <param name="Product">«کد عنوان».</param>
public sealed record OpenWorkOrderDto(long Id, int DocNo, int ProductId, string Product, int BomId, decimal Remaining, int OutputWarehouseId, string DueDate);

public sealed record PlannedWorkOrder(int ProductId, decimal Quantity, string? StartDate, string DueDate, string? Description = null);

/// <summary>دستور تولید: برنامه، آزادسازی، پیگیری با گزارش‌های تولید و مواد لازم. سند انبار و حسابداری ندارد.</summary>
public class WorkOrderService(IProductionDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IProcessGate gate)
{
    private DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <param name="openOnly">فقط دستورهایی که مانده تولید دارند.</param>
    public async Task<List<WorkOrderListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, WorkOrderStatus? status, bool openOnly, CancellationToken ct, int? latest = null)
    {
        access.Demand(ProductionPermissions.OrderView);
        var query = db.WorkOrders.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(o => o.CreatedBy == access.UserId);
        if (PersianDate.TryParse(fromDate, out var from)) query = query.Where(o => o.DueDate >= from);
        if (PersianDate.TryParse(toDate, out var to)) query = query.Where(o => o.DueDate <= to);
        if (status is { } s) query = query.Where(o => o.Status == s);
        var rows = await query.OrderByDescending(o => o.DocNo).Select(o => new { o.Id, o.DocNo, o.DocDate, o.ProductId, o.BomId, o.Quantity, o.StartDate, o.DueDate, o.Status, o.SalesOrderLineId, o.Description })
            .Join(db.WorkOrderProgress, o => o.Id, p => p.OrderId, (o, p) => new { O = o, p.Done, p.Remaining }).ToListAsync(ct);
        if (openOnly) rows = rows.Where(r => r.Remaining > 0).ToList();
        var items = await ItemsAsync(rows.Select(r => r.O.ProductId), ct);
        var boms = await db.Boms.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Code, ct);
        var sales = await SalesAsync(rows.Select(r => r.O.SalesOrderLineId), ct);
        var today = Today;
        term = PersianText.NormalizeOrNull(term);
        return rows.OrderByDescending(r => r.O.DocNo).Select(r => new WorkOrderListItemDto(r.O.Id, r.O.DocNo, PersianDate.ToPersian(r.O.DocDate), r.O.ProductId, items[r.O.ProductId].Text, items[r.O.ProductId].Unit, boms.GetValueOrDefault(r.O.BomId, "?"),
                r.O.Quantity, r.Done, r.Remaining, Text(r.O.StartDate), PersianDate.ToPersian(r.O.DueDate), r.O.Status, r.Remaining > 0 && r.O.DueDate < today,
                r.O.SalesOrderLineId is long l && sales.TryGetValue(l, out var so) ? $"سفارش فروش {so.DocNo:000000}" : null, r.O.Description))
            .Where(r => term is null || r.Product.Contains(term) || (r.Description ?? "").Contains(term) || (r.SalesOrder ?? "").Contains(term) || r.DocNo.ToString() == term).Take(latest ?? int.MaxValue).ToList();
    }

    public async Task<WorkOrderDto> GetAsync(long id, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderView);
        var o = await LoadAsync(id, false, ct);
        var progress = await db.WorkOrderProgress.FirstAsync(p => p.OrderId == id, ct);
        var bom = await db.Boms.AsNoTracking().Include(b => b.Materials).Include(b => b.Operations).FirstAsync(b => b.Id == o.BomId, ct);
        // دستور کامل یا بسته، مواد کل مقدارش را نشان می‌دهد
        var ratio = bom.Ratio(progress.Remaining > 0 ? progress.Remaining : o.Quantity);
        var item = (await ItemsAsync([o.ProductId], ct))[o.ProductId];
        var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var warehouse = await db.Warehouses.Where(w => w.Id == o.OutputWarehouseId).Select(w => w.Title).FirstOrDefaultAsync(ct);
        var sales = (await SalesAsync([o.SalesOrderLineId], ct)).Values.FirstOrDefault();
        var reports = await db.Reports.AsNoTracking().Where(r => r.WorkOrderId == id).OrderBy(r => r.ReportDate).ThenBy(r => r.DocNo).Select(r => new { r.Id, r.DocNo, r.ReportDate, r.Quantity }).ToListAsync(ct);
        return new WorkOrderDto(o.Id, o.DocNo, PersianDate.ToPersian(o.DocDate), o.ProductId, item.Code, item.Title, item.Unit, o.BomId, $"{bom.Code} {bom.Title}", o.Quantity, progress.Done, progress.Remaining, Text(o.StartDate), PersianDate.ToPersian(o.DueDate),
            o.OutputWarehouseId, warehouse ?? "?", o.Status, progress.Remaining > 0 && o.DueDate < Today, o.CloseReason, o.Description, sales?.OrderId, sales?.DocNo,
            await MaterialsAsync(bom, ratio, id, ct),
            bom.Operations.OrderBy(x => x.RowNo).Select(x => new WorkOrderOperationDto(x.CostCenterId, centers.GetValueOrDefault(x.CostCenterId, "?"), Math.Round(x.ManSeconds * ratio / 3600, 2), Math.Round(x.MachineSeconds * ratio / 3600, 2))).ToList(),
            reports.Select(r => new WorkOrderReportDto(r.Id, r.DocNo, PersianDate.ToPersian(r.ReportDate), r.Quantity)).ToList());
    }

    /// <summary>مواد یک مقدار از فرمول با موجودی امروز (فرم دستور تازه هم نشانش می‌دهد).</summary>
    public async Task<WorkOrderPreviewDto> PreviewAsync(int bomId, decimal quantity, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderView);
        var bom = await db.Boms.AsNoTracking().Include(b => b.Materials).FirstOrDefaultAsync(b => b.Id == bomId, ct) ?? throw new NotFoundException("فرمول ساخت پیدا نشد.");
        return new WorkOrderPreviewDto(bom.OutputWarehouseId, quantity <= 0 ? [] : await MaterialsAsync(bom, bom.Ratio(quantity), null, ct));
    }

    private async Task<List<WorkOrderMaterialDto>> MaterialsAsync(Bom bom, decimal ratio, long? orderId, CancellationToken ct)
    {
        var needs = bom.Materials.GroupBy(m => (m.ItemId, Warehouse: m.WarehouseId ?? bom.IssueWarehouseId)).Select(g => (g.Key.ItemId, g.Key.Warehouse, Quantity: g.Sum(m => m.StandardFor(ratio)), Row: g.Min(m => m.RowNo))).OrderBy(x => x.Row).ToList();
        var ids = needs.Select(n => n.ItemId).Distinct().ToList();
        var items = await ItemsAsync(ids, ct);
        var allowed = access.Allowed(ScopeKind.Warehouse);
        var stock = (await db.Stock.Where(s => ids.Contains(s.ItemId)).ToListAsync(ct)).Where(s => allowed is null || allowed.Contains(s.WarehouseId)).ToLookup(s => s.ItemId);
        var coming = await db.PurchaseLines.Where(l => l.Remaining > 0 && ids.Contains(l.ItemId)).GroupBy(l => l.ItemId).Select(g => new { g.Key, Qty = g.Sum(l => l.Remaining) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        foreach (var w in await db.WorkOrderProgress.Where(p => p.Remaining > 0 && ids.Contains(p.ItemId) && p.OrderId != (orderId ?? 0)).GroupBy(p => p.ItemId).Select(g => new { g.Key, Qty = g.Sum(p => p.Remaining) }).ToListAsync(ct))
            coming[w.Key] = coming.GetValueOrDefault(w.Key) + w.Qty;
        foreach (var q in await db.PurchaseRequests.Where(l => l.Remaining > 0 && ids.Contains(l.ItemId)).GroupBy(l => l.ItemId).Select(g => new { g.Key, Qty = g.Sum(l => l.Remaining) }).ToListAsync(ct))
            coming[q.Key] = coming.GetValueOrDefault(q.Key) + q.Qty;
        var made = (await db.Boms.Where(b => b.IsActive && ids.Contains(b.ProductId)).Select(b => b.ProductId).Distinct().ToListAsync(ct)).ToHashSet();
        var warehouses = await db.Warehouses.ToDictionaryAsync(w => w.Id, w => w.Title, ct);
        return needs.Select(n =>
        {
            var i = items[n.ItemId];
            var here = stock[n.ItemId].Where(s => s.WarehouseId == n.Warehouse).Sum(s => s.Quantity);
            return new WorkOrderMaterialDto(n.ItemId, i.Code, i.Title, i.Unit, n.Warehouse, warehouses.GetValueOrDefault(n.Warehouse, "?"), n.Quantity, here, stock[n.ItemId].Sum(s => s.Quantity) - here, coming.GetValueOrDefault(n.ItemId), i.CanPurchase, made.Contains(n.ItemId));
        }).ToList();
    }

    /// <summary>دستورهای آزادشده با مانده، برای گزارش تولید.</summary>
    public async Task<List<OpenWorkOrderDto>> OpenAsync(int? productId, CancellationToken ct)
    {
        access.DemandAny(ProductionPermissions.OrderView, ProductionPermissions.ReportView);
        var rows = await db.WorkOrderProgress.Where(p => p.Status == WorkOrderStatus.Released && p.Remaining > 0 && (productId == null || p.ItemId == productId)).OrderBy(p => p.DueDate).ThenBy(p => p.DocNo).ToListAsync(ct);
        var items = await ItemsAsync(rows.Select(r => r.ItemId), ct);
        return rows.Select(r => new OpenWorkOrderDto(r.OrderId, r.DocNo, r.ItemId, items[r.ItemId].Text, r.BomId, r.Remaining, r.WarehouseId, PersianDate.ToPersian(r.DueDate))).ToList();
    }

    public async Task<long> CreateAsync(SaveWorkOrderRequest r, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderCreate);
        await using var tx = await uow.BeginAsync(ct);
        var order = await NewAsync(ct);
        await ApplyAsync(order, r, ct);
        db.Add(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return order.Id;
    }

    /// <summary>چند دستور «در برنامه» از پیشنهادهای برنامه‌ریزی مواد، هر کدام با فرمول پیش‌فرض محصول.</summary>
    public async Task<int> CreateManyAsync(List<PlannedWorkOrder> planned, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderCreate);
        if (planned.Count == 0) throw new DomainException("ردیفی انتخاب نشده است.");
        await using var tx = await uow.BeginAsync(ct);
        foreach (var p in planned)
        {
            var order = await NewAsync(ct);
            var bom = await DefaultBomAsync(p.ProductId, ct);
            await ApplyAsync(order, new SaveWorkOrderRequest(PersianDate.ToPersian(Today), bom.Id, p.Quantity, p.StartDate, p.DueDate, bom.OutputWarehouseId, p.Description), ct);
            db.Add(order);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return planned.Count;
    }

    /// <summary>دستور «در برنامه» برای مانده ردیف‌های تولیدی یک سفارش فروش که هنوز دستور ندارند؛ تعداد دستورهای ساخته‌شده.</summary>
    public async Task<int> CreateFromSalesAsync(long salesOrderId, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:WorkOrder", ct); // دو کاربر برای یک سفارش
        var lines = await db.SalesLines.Where(l => l.OrderId == salesOrderId && l.IsGoods && l.Remaining > 0).OrderBy(l => l.RowNo).ToListAsync(ct);
        if (lines.Count == 0) throw new DomainException("این سفارش مانده کالایی برای تولید ندارد.");
        await gate.DemandApprovedAsync("SalesOrder", salesOrderId, ct);
        var ids = lines.Select(l => l.LineId).ToList();
        var planned = await db.WorkOrderProgress.Where(p => p.SalesOrderLineId != null && ids.Contains(p.SalesOrderLineId.Value)).GroupBy(p => p.SalesOrderLineId!.Value)
            .Select(g => new { g.Key, Qty = g.Sum(p => p.Status == WorkOrderStatus.Closed ? p.Done : p.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var makeable = (await db.Boms.Where(b => b.IsActive).Select(b => b.ProductId).Distinct().ToListAsync(ct)).ToHashSet();
        var count = 0;
        foreach (var l in lines.Where(l => makeable.Contains(l.ItemId)))
        {
            var quantity = Math.Min(l.Remaining, l.Quantity - planned.GetValueOrDefault(l.LineId));
            if (quantity <= 0) continue;
            var bom = await DefaultBomAsync(l.ItemId, ct);
            var order = await NewAsync(ct);
            var due = l.DeliveryDate is { } d && d > Today ? d : Today;
            await ApplyAsync(order, new SaveWorkOrderRequest(PersianDate.ToPersian(Today), bom.Id, quantity, null, PersianDate.ToPersian(due), bom.OutputWarehouseId, null, l.LineId), ct);
            db.Add(order);
            await db.SaveChangesAsync(ct);
            count++;
        }
        if (count == 0) throw new DomainException(lines.Any(l => makeable.Contains(l.ItemId)) ? "همه کالاهای تولیدی این سفارش دستور تولید دارند." : "هیچ کالای این سفارش فرمول ساخت فعال ندارد.");
        await tx.CommitAsync(ct);
        return count;
    }

    public async Task UpdateAsync(long id, SaveWorkOrderRequest r, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderEdit);
        await using var tx = await uow.BeginAsync(ct);
        var order = await LoadAsync(id, true, ct);
        await ApplyAsync(order, r, ct);
        order.Touch(Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderDelete);
        await using var tx = await uow.BeginAsync(ct);
        var order = await LoadAsync(id, true, ct);
        if (await db.Reports.AnyAsync(r => r.WorkOrderId == id, ct)) throw new DomainException($"از دستور تولید {order.DocNo:000000} گزارش تولید ثبت شده است و حذف نمی‌شود؛ برای بی‌اثر کردن باقی‌مانده، آن را ببندید.");
        db.Remove(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>آزادسازی: از این پس گزارش تولید می‌پذیرد؛ اگر فرایند تأیید دارد اول باید تأیید شده باشد.</summary>
    public async Task ReleaseAsync(long id, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderRelease);
        var order = await LoadAsync(id, true, ct);
        await gate.DemandApprovedAsync("WorkOrder", id, ct);
        order.Release(Now);
        await db.SaveChangesAsync(ct);
    }

    public async Task HoldAsync(long id, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderRelease);
        var order = await LoadAsync(id, true, ct);
        order.Hold(await DoneAsync(id, ct));
        await db.SaveChangesAsync(ct);
    }

    public async Task CloseAsync(long id, string? reason, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderRelease);
        var order = await LoadAsync(id, true, ct);
        order.Close(reason);
        await db.SaveChangesAsync(ct);
    }

    public async Task ReopenAsync(long id, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderRelease);
        var order = await LoadAsync(id, true, ct);
        order.Reopen();
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------

    private async Task<WorkOrder> NewAsync(CancellationToken ct)
    {
        await uow.LockAsync("no:WorkOrder", ct);
        return new WorkOrder((await db.WorkOrders.MaxAsync(o => (int?)o.DocNo, ct) ?? 0) + 1, user.UserId, Now);
    }

    private async Task<Bom> DefaultBomAsync(int productId, CancellationToken ct)
    {
        var today = Today;
        var boms = await db.Boms.AsNoTracking().Where(b => b.ProductId == productId && b.IsActive).ToListAsync(ct);
        return boms.Where(b => b.IsValidOn(today)).OrderByDescending(b => b.IsDefault).ThenBy(b => b.Id).FirstOrDefault()
               ?? throw new DomainException($"«{(await ItemsAsync([productId], ct))[productId].Title}» فرمول ساخت فعال و معتبر ندارد.");
    }

    private Task<decimal> DoneAsync(long id, CancellationToken ct) => db.WorkOrderProgress.Where(p => p.OrderId == id).Select(p => p.Done).FirstOrDefaultAsync(ct);

    private async Task ApplyAsync(WorkOrder order, SaveWorkOrderRequest r, CancellationToken ct)
    {
        var due = PersianDate.Parse(r.DueDate);
        var bom = await db.Boms.AsNoTracking().FirstOrDefaultAsync(b => b.Id == r.BomId, ct) ?? throw new DomainException("فرمول ساخت انتخاب نشده یا پیدا نشد.");
        if (bom.Id != order.BomId && !bom.IsActive) throw new DomainException($"فرمول {bom.Code} غیرفعال است.");
        if (!await db.Warehouses.AnyAsync(w => w.Id == r.OutputWarehouseId, ct)) throw new DomainException("انبار رسید محصول انتخاب نشده یا پیدا نشد.");
        access.DemandScope(ScopeKind.Warehouse, r.OutputWarehouseId);
        order.Set(PersianDate.Parse(r.Date), bom, r.Quantity, string.IsNullOrWhiteSpace(r.StartDate) ? null : PersianDate.Parse(r.StartDate), due, r.OutputWarehouseId, r.Description, order.Id == 0 ? 0 : await DoneAsync(order.Id, ct), r.SalesOrderLineId);
    }

    private async Task<WorkOrder> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var order = await (tracking ? db.WorkOrders : db.WorkOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException($"دستور تولید با شناسه {id} پیدا نشد.");
        access.DemandOwner(order.CreatedBy);
        return order;
    }

    private async Task<Dictionary<int, ProductionItemRef>> ItemsAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Items.Where(i => list.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
    }

    private async Task<Dictionary<long, SalesOrderLineRef>> SalesAsync(IEnumerable<long?> lineIds, CancellationToken ct)
    {
        var ids = lineIds.OfType<long>().Distinct().ToList();
        return ids.Count == 0 ? [] : await db.SalesLines.Where(l => ids.Contains(l.LineId)).ToDictionaryAsync(l => l.LineId, ct);
    }

    private static string? Text(DateOnly? d) => d is { } x ? PersianDate.ToPersian(x) : null;
}

/// <summary>دستور تولیدی که موعدش گذشته، و دستور آزادنشده‌ای که روز شروعش رسیده است.</summary>
public class ProductionReminders(IProductionDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Late = "prd.order.late", Waiting = "prd.order.release";

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(ProductionPermissions.OrderView)) yield return new(Late, "دستور تولید دیرکرد");
            if (access.Has(ProductionPermissions.OrderRelease)) yield return new(Waiting, "دستور تولید منتظر آزادسازی");
        }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));
        var own = access.OwnDocsOnly ? access.UserId : (int?)null;
        var open = db.WorkOrderProgress.Where(p => p.Remaining > 0 && (own == null || db.WorkOrders.Any(o => o.Id == p.OrderId && o.CreatedBy == own)));
        var result = new List<Reminder>();
        if (access.Has(ProductionPermissions.OrderView) && await open.CountAsync(p => p.DueDate < today, ct) is > 0 and var late)
            result.Add(new(Late, $"موعد {late} دستور تولید گذشته و هنوز کامل تولید نشده است.", "/production/orders?open=true", true));
        if (access.Has(ProductionPermissions.OrderRelease) && await open.CountAsync(p => p.Status == WorkOrderStatus.Planned && p.StartDate <= today, ct) is > 0 and var waiting)
            result.Add(new(Waiting, $"روز شروع {waiting} دستور تولید رسیده و هنوز آزاد نشده است.", "/production/orders?open=true", true));
        return result;
    }
}
