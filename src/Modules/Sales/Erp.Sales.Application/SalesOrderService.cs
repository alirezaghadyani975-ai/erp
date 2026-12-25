using Erp.Inventory.Contracts;
using Erp.Sales.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Sales.Application;

/// <param name="Id">ردیف موجود؛ خالی = تازه.</param>
public sealed record SalesOrderLineRequest(long? Id, int ItemId, decimal Quantity, decimal UnitPrice, decimal Discount = 0, decimal VatAmount = 0, string? Description = null, PackInput? Pack = null);

/// <param name="WarehouseId">انبار تحویل و رزرو؛ اگر سفارش کالا دارد الزامی است.</param>
/// <param name="Reserve">مانده تحویل‌نشده برای این سفارش نگه داشته شود.</param>
public sealed record SaveSalesOrderRequest(string Date, string? DeliveryDate, int CustomerId, int? WarehouseId, long? QuoteId, string? CustomerRef, bool Reserve, string? Description, string? Terms, List<SalesOrderLineRequest> Lines);

public sealed record SalesOrderListItemDto(long Id, int DocNo, string Date, string? DeliveryDate, string CustomerName, string? CustomerRef, decimal Total, OrderProgress Progress, decimal Percent, bool Late, string? Description);

/// <param name="Done">تحویل‌شده (کالا با حواله، خدمت با فاکتور).</param>
public sealed record SalesOrderLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, ItemKind ItemKind, decimal Quantity, PackInput? Pack, string? PackUnit,
    decimal UnitPrice, decimal Discount, decimal Amount, decimal VatAmount, string? Description, decimal Done, decimal Remaining);

public sealed record OrderDocDto(long Id, int DocNo, string Date);

public sealed record SalesOrderDto(long Id, int DocNo, string Date, string? DeliveryDate, int CustomerId, string CustomerName, int? WarehouseId, string? Warehouse, long? QuoteId, int? QuoteNo, string? CustomerRef, bool Reserve,
    OrderStatus Status, OrderProgress Progress, string? CloseReason, decimal GrossAmount, decimal DiscountAmount, decimal VatAmount, decimal Total, string? Description, string? Terms,
    List<SalesOrderLineDto> Lines, List<OrderDocDto> Issues, List<OrderDocDto> Invoices);

/// <summary>سفارش فروش: تعهد تحویل و رزرو موجودی. حواله فروش از روی آن پر می‌شود و مانده‌اش از همان حواله‌ها حساب می‌شود.</summary>
public class SalesOrderService(ISalesDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IItemPacks packs, IProcessGate gate, CustomerTermsService credit)
{
    private DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));

    /// <param name="openOnly">فقط سفارش‌هایی که هنوز تحویل دارند.</param>
    /// <param name="latest">فقط این تعداد تازه‌ترین فرم (فهرست کنار فرم روی داده سنگین).</param>
    public async Task<List<SalesOrderListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, bool openOnly, CancellationToken ct, int? latest = null)
    {
        access.Demand(SalesPermissions.OrderView);
        var query = db.Orders.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(o => o.CreatedBy == access.UserId);
        if (!string.IsNullOrWhiteSpace(fromDate)) { var f = PersianDate.Parse(fromDate); query = query.Where(o => o.DocDate >= f); }
        if (!string.IsNullOrWhiteSpace(toDate)) { var t = PersianDate.Parse(toDate); query = query.Where(o => o.DocDate <= t); }
        if (openOnly) query = query.Where(o => o.Status == OrderStatus.Open && db.OrderLines.Any(l => l.OrderId == o.Id && l.Remaining > 0));
        var rows = await query.OrderByDescending(o => o.DocDate).ThenByDescending(o => o.DocNo).Take(latest ?? int.MaxValue).Select(o => new
        {
            o.Id, o.DocNo, o.DocDate, o.DeliveryDate, o.CustomerRef, o.Status, Total = o.GrossAmount - o.DiscountAmount + o.VatAmount, o.Description, o.WarehouseId,
            Customer = db.Customers.Where(c => c.Id == o.CustomerId).Select(c => c.DisplayName).FirstOrDefault(),
        }).ToListAsync(ct);
        rows = rows.Where(r => r.WarehouseId is not int w || access.CanUse(ScopeKind.Warehouse, w)).ToList();
        term = PersianText.NormalizeOrNull(term);
        if (term is not null) rows = rows.Where(r => (r.Customer ?? "").Contains(term) || (r.Description ?? "").Contains(term) || (r.CustomerRef ?? "").Contains(term) || r.DocNo.ToString() == term).ToList();
        var lines = (rows.Count > 500 ? await db.OrderLines.Select(l => new { l.OrderId, l.Quantity, l.Done }).ToListAsync(ct)
            : await ProgressAsync(rows.Select(r => r.Id).ToList()).Select(l => new { l.OrderId, l.Quantity, l.Done }).ToListAsync(ct)).ToLookup(l => l.OrderId);
        return rows.Select(r =>
        {
            var own = lines[r.Id].Select(l => (l.Quantity, l.Done)).ToList();
            var progress = OrderProgresses.Of(r.Status, own);
            // درصد ردیف‌ها با وزن برابر؛ مقدار کالاهای مختلف جمع‌شدنی نیست
            var percent = own.Count == 0 ? 0 : Math.Round(own.Average(l => Math.Min(l.Done / l.Quantity, 1)) * 100, 0);
            return new SalesOrderListItemDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.DeliveryDate is { } d ? PersianDate.ToPersian(d) : null, r.Customer ?? "?", r.CustomerRef, r.Total, progress, percent,
                progress is OrderProgress.None or OrderProgress.Partial && r.DeliveryDate < Today, r.Description);
        }).ToList();
    }

    private IQueryable<SalesOrderLineRef> ProgressAsync(List<long> orderIds) => db.OrderLines.Where(l => orderIds.Contains(l.OrderId));

    public async Task<SalesOrderDto> GetAsync(long id, CancellationToken ct)
    {
        access.DemandAny(SalesPermissions.OrderView, SalesPermissions.InvoiceCreate);
        var o = await LoadAsync(id, false, ct);
        var progress = await db.OrderLines.Where(l => l.OrderId == id).ToDictionaryAsync(l => l.LineId, ct);
        var ids = o.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var units = await db.Units.ToDictionaryAsync(u => u.Id, u => u.Title, ct);
        var lineIds = o.Lines.Select(l => l.Id).ToList();
        var stock = await db.StockLines.Where(s => s.SalesOrderLineId != null && lineIds.Contains(s.SalesOrderLineId.Value)).Select(s => new { s.Id, s.DocId, s.DocNo, s.DocDate }).ToListAsync(ct);
        var stockIds = stock.Select(s => s.Id).ToList();
        var invoices = await db.SalesInvoices.Where(i => i.Lines.Any(l => (l.OrderLineId != null && lineIds.Contains(l.OrderLineId.Value)) || (l.IssueLineId != null && stockIds.Contains(l.IssueLineId.Value))))
            .OrderBy(i => i.DocNo).Select(i => new { i.Id, i.DocNo, i.DocDate }).ToListAsync(ct);
        return new SalesOrderDto(o.Id, o.DocNo, PersianDate.ToPersian(o.DocDate), o.DeliveryDate is { } d ? PersianDate.ToPersian(d) : null, o.CustomerId,
            await db.Customers.Where(c => c.Id == o.CustomerId).Select(c => c.DisplayName).FirstOrDefaultAsync(ct) ?? "?", o.WarehouseId,
            o.WarehouseId is int w ? await db.Warehouses.Where(x => x.Id == w).Select(x => x.Title).FirstOrDefaultAsync(ct) : null, o.QuoteId,
            o.QuoteId is long q ? await db.Quotes.Where(x => x.Id == q).Select(x => (int?)x.DocNo).FirstOrDefaultAsync(ct) : null, o.CustomerRef, o.Reserve, o.Status,
            OrderProgresses.Of(o.Status, progress.Values.Select(p => (p.Quantity, p.Done)).ToList()), o.CloseReason, o.GrossAmount, o.DiscountAmount, o.VatAmount, o.Total, o.Description, o.Terms,
            o.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items.GetValueOrDefault(l.ItemId);
                var p = progress.GetValueOrDefault(l.Id);
                return new SalesOrderLineDto(l.Id, l.RowNo, l.ItemId, i?.Code ?? "?", i?.Title ?? "?", i?.UnitTitle ?? "", i?.Kind ?? ItemKind.Goods, l.Quantity,
                    l.PackUnitId is short u ? new PackInput(u, l.PackQuantity!.Value) : null, l.PackUnitId is short pu ? units.GetValueOrDefault(pu) : null, l.UnitPrice, l.Discount, l.Amount, l.VatAmount, l.Description, p?.Done ?? 0, p?.Remaining ?? 0);
            }).ToList(),
            stock.DistinctBy(s => s.DocId).OrderBy(s => s.DocNo).Select(s => new OrderDocDto(s.DocId, s.DocNo, PersianDate.ToPersian(s.DocDate))).ToList(),
            invoices.Select(i => new OrderDocDto(i.Id, i.DocNo, PersianDate.ToPersian(i.DocDate))).ToList());
    }

    public async Task<long> CreateAsync(SaveSalesOrderRequest r, CancellationToken ct)
    {
        access.Demand(SalesPermissions.OrderCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:SalesOrder", ct);
        var order = new SalesOrder((await db.Orders.MaxAsync(o => (int?)o.DocNo, ct) ?? 0) + 1, user.UserId, clock.GetUtcNow().UtcDateTime);
        var customer = await ApplyAsync(order, r, new Dictionary<long, decimal>(), ct);
        db.Add(order);
        await db.SaveChangesAsync(ct);
        await credit.DemandCreditAsync(customer, ct, order.Total, "سفارش");
        await tx.CommitAsync(ct);
        return order.Id;
    }

    public async Task UpdateAsync(long id, SaveSalesOrderRequest r, CancellationToken ct)
    {
        access.Demand(SalesPermissions.OrderEdit);
        await using var tx = await uow.BeginAsync(ct);
        var order = await LoadAsync(id, true, ct);
        if (order.Status == OrderStatus.Closed) throw new DomainException("سفارش بسته اصلاح نمی‌شود؛ اول «دوباره باز» کنید.");
        var done = await db.OrderLines.Where(l => l.OrderId == id && l.Done > 0).ToDictionaryAsync(l => l.LineId, l => l.Done, ct);
        if (done.Count > 0 && order.CustomerId != r.CustomerId) throw new DomainException("بخشی از این سفارش تحویل شده است و مشتری‌اش عوض نمی‌شود.");
        var before = order.Total;
        var customer = await ApplyAsync(order, r, done, ct);
        order.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        if (order.Total > before) await credit.DemandCreditAsync(customer, ct, order.Total, "سفارش");
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(SalesPermissions.OrderDelete);
        await using var tx = await uow.BeginAsync(ct);
        var order = await LoadAsync(id, true, ct);
        if (await db.OrderLines.AnyAsync(l => l.OrderId == id && l.Done > 0, ct)) throw new DomainException($"بخشی از سفارش فروش {order.DocNo:000000} تحویل یا فاکتور شده است و حذف نمی‌شود؛ برای بی‌اثر کردن باقی‌مانده، سفارش را ببندید.");
        db.Remove(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>باقی‌مانده دیگر تحویل نمی‌شود و رزروش آزاد می‌شود.</summary>
    public async Task CloseAsync(long id, string? reason, CancellationToken ct)
    {
        access.Demand(SalesPermissions.OrderEdit);
        var order = await LoadAsync(id, true, ct);
        order.Close(reason);
        await db.SaveChangesAsync(ct);
    }

    public async Task ReopenAsync(long id, CancellationToken ct)
    {
        access.Demand(SalesPermissions.OrderEdit);
        var order = await LoadAsync(id, true, ct);
        order.Reopen();
        await db.SaveChangesAsync(ct);
    }

    private async Task<CustomerRef> ApplyAsync(SalesOrder order, SaveSalesOrderRequest r, Dictionary<long, decimal> done, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == r.CustomerId, ct) ?? throw new DomainException("مشتری انتخاب نشده یا پیدا نشد.");
        if (!customer.IsActive && customer.Id != order.CustomerId) throw new DomainException($"شخص «{customer.DisplayName}» غیرفعال است.");
        var previous = order.Lines.Select(l => l.ItemId).ToHashSet();
        var ids = r.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var row = 0;
        foreach (var l in r.Lines)
        {
            row++;
            var item = items.GetValueOrDefault(l.ItemId) ?? throw new DomainException($"ردیف {row}: کالا انتخاب نشده یا پیدا نشد.");
            if (!item.IsActive && !previous.Contains(item.Id)) throw new DomainException($"ردیف {row}: «{item.Title}» غیرفعال است.");
            if (item is { Kind: ItemKind.Goods, CanSell: false }) throw new DomainException($"ردیف {row}: «{item.Title}» از نوعی است که فروختنی نیست.");
            if (item.VatExempt && l.VatAmount != 0) throw new DomainException($"ردیف {row}: «{item.Title}» معاف از ارزش افزوده است.");
        }
        var goods = items.Values.Any(i => i.Kind == ItemKind.Goods);
        if (goods)
        {
            var warehouse = await db.Warehouses.FirstOrDefaultAsync(w => w.Id == r.WarehouseId, ct) ?? throw new DomainException("انبار تحویل را انتخاب کنید.");
            if (!warehouse.IsActive && warehouse.Id != order.WarehouseId) throw new DomainException($"انبار «{warehouse.Title}» غیرفعال است.");
            access.DemandScope(ScopeKind.Warehouse, warehouse.Id);
        }
        await packs.DemandAsync(r.Lines.Select(l => (l.ItemId, l.Quantity, l.Pack)).ToList(), ct);
        if (r.QuoteId is long quote && order.QuoteId != quote)
        {
            if (await db.Quotes.Where(q => q.Id == quote).Select(q => (int?)q.CustomerId).FirstOrDefaultAsync(ct) != customer.Id) throw new DomainException("پیش‌فاکتور مال مشتری این سفارش نیست.");
            if (await db.Orders.Where(o => o.QuoteId == quote && o.Id != order.Id).Select(o => (int?)o.DocNo).FirstOrDefaultAsync(ct) is int other) throw new DomainException($"از این پیش‌فاکتور قبلاً سفارش {other:000000} ثبت شده است.");
            await gate.DemandApprovedAsync("Quote", quote, ct);
        }
        order.SetHeader(PersianDate.Parse(r.Date), string.IsNullOrWhiteSpace(r.DeliveryDate) ? null : PersianDate.Parse(r.DeliveryDate), customer.Id, goods ? r.WarehouseId : null, r.QuoteId, r.CustomerRef, r.Reserve, r.Description, r.Terms);
        order.SetLines(r.Lines.Select(l => new OrderLineInput(l.Id, l.ItemId, l.Quantity, l.UnitPrice, l.Discount, l.VatAmount, l.Description, l.Pack)).ToList(), done);
        return customer;
    }

    private async Task<SalesOrder> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.Orders.Include(o => o.Lines).AsQueryable();
        var order = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException($"سفارش فروش با شناسه {id} پیدا نشد.");
        access.DemandOwner(order.CreatedBy);
        if (order.WarehouseId is int w) access.DemandScope(ScopeKind.Warehouse, w);
        return order;
    }
}

/// <summary>سفارش‌های فروشی که تاریخ تحویلشان گذشته و هنوز مانده دارند.</summary>
public class SalesOrderReminders(ISalesDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Late = "sls.order.late";

    public IEnumerable<ReminderKind> Kinds => access.Has(SalesPermissions.OrderView) ? [new(Late, "سفارش فروش دیرکرده")] : [];

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        if (!access.Has(SalesPermissions.OrderView)) return [];
        var today = DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));
        var allowed = access.Allowed(ScopeKind.Warehouse)?.ToList();
        var own = access.OwnDocsOnly ? access.UserId : (int?)null;
        var count = await db.Orders.CountAsync(o => o.Status == OrderStatus.Open && o.DeliveryDate < today && (own == null || o.CreatedBy == own) && (allowed == null || o.WarehouseId == null || allowed.Contains(o.WarehouseId.Value))
            && db.OrderLines.Any(l => l.OrderId == o.Id && l.Remaining > 0), ct);
        return count == 0 ? [] : [new(Late, $"تاریخ تحویل {count} سفارش فروش گذشته و هنوز کامل تحویل نشده است.", "/sales/orders?open=true", true)];
    }
}
