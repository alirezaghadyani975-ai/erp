using Erp.Accounting.Contracts;
using Erp.Inventory.Contracts;
using Erp.Purchases.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Purchases.Application;

// ---------- استعلام ----------

public sealed record InquiryLineRequest(int ItemId, decimal Quantity, long? RequestLineId = null, int? WinnerId = null, string? Description = null);

/// <param name="Prices">فی هر ردیف به ترتیب ردیف‌ها؛ خالی = قیمت نداده.</param>
public sealed record InquiryOfferRequest(int SupplierId, short? DeliveryDays, string? PaymentTerms, string? Description, List<decimal?> Prices);

public sealed record SaveInquiryRequest(string Date, string? Deadline, string? Description, List<InquiryLineRequest> Lines, List<InquiryOfferRequest> Offers);

/// <param name="Decided">تعداد ردیف‌هایی که فروشنده‌شان انتخاب شده است.</param>
public sealed record InquiryListItemDto(long Id, int DocNo, string Date, string? Deadline, int LineCount, int Decided, int OfferCount, string Suppliers, string? OrderNos, string? Description);

public sealed record InquiryLineDto(short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, long? RequestLineId, int? RequestNo, long? RequestId, int? WinnerId, string? Description);

/// <param name="Order">سفارش خریدی که از این استعلام برای همین فروشنده ثبت شده.</param>
public sealed record InquiryOfferDto(int SupplierId, string Supplier, short? DeliveryDays, string? PaymentTerms, string? Description, List<decimal?> Prices, PurchaseDocDto? Order);

public sealed record InquiryDto(long Id, int DocNo, string Date, string? Deadline, string? Description, List<InquiryLineDto> Lines, List<InquiryOfferDto> Offers);

/// <summary>استعلام قیمت: مقایسه پیشنهاد چند فروشنده و انتخاب فروشنده هر ردیف. با ثبت اولین سفارش خرید از آن قفل می‌شود.</summary>
public class PurchaseInquiryService(IPurchasesDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IProcessGate gate)
{
    public async Task<List<InquiryListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, CancellationToken ct, int? latest = null)
    {
        access.Demand(PurchasePermissions.InquiryView);
        var query = db.Inquiries.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(q => q.CreatedBy == access.UserId);
        if (!string.IsNullOrWhiteSpace(fromDate)) { var f = PersianDate.Parse(fromDate); query = query.Where(q => q.DocDate >= f); }
        if (!string.IsNullOrWhiteSpace(toDate)) { var t = PersianDate.Parse(toDate); query = query.Where(q => q.DocDate <= t); }
        var rows = await query.OrderByDescending(q => q.DocDate).ThenByDescending(q => q.DocNo).Take(latest ?? int.MaxValue).Select(q => new
        {
            q.Id, q.DocNo, q.DocDate, q.Deadline, q.Description, Lines = q.Lines.Count, Decided = q.Lines.Count(l => l.WinnerId != null), Suppliers = q.Offers.Select(o => o.SupplierId).ToList(),
            Orders = db.Orders.Where(o => o.InquiryId == q.Id).Select(o => o.DocNo).ToList(),
        }).ToListAsync(ct);
        var ids = rows.SelectMany(r => r.Suppliers).Distinct().ToList();
        var names = await db.Parties.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        term = PersianText.NormalizeOrNull(term);
        return rows.Select(r => new InquiryListItemDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.Deadline is { } d ? PersianDate.ToPersian(d) : null, r.Lines, r.Decided, r.Suppliers.Count,
                string.Join("، ", r.Suppliers.Select(s => names.GetValueOrDefault(s, "?"))), r.Orders.Count == 0 ? null : string.Join("، ", r.Orders.Order().Select(o => o.ToString("000000"))), r.Description))
            .Where(r => term is null || r.Suppliers.Contains(term) || (r.Description ?? "").Contains(term) || r.DocNo.ToString() == term).ToList();
    }

    public async Task<InquiryDto> GetAsync(long id, CancellationToken ct)
    {
        access.DemandAny(PurchasePermissions.InquiryView, PurchasePermissions.OrderCreate);
        var q = await LoadAsync(id, false, ct);
        var ids = q.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var requestIds = q.Lines.Where(l => l.RequestLineId is not null).Select(l => l.RequestLineId!.Value).ToList();
        var requests = await db.RequestLines.Where(l => requestIds.Contains(l.LineId)).ToDictionaryAsync(l => l.LineId, ct);
        var suppliers = q.Offers.Select(o => o.SupplierId).ToList();
        var names = await db.Parties.Where(p => suppliers.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var orders = await db.Orders.Where(o => o.InquiryId == id).Select(o => new { o.Id, o.DocNo, o.DocDate, o.SupplierId }).ToListAsync(ct);
        return new InquiryDto(q.Id, q.DocNo, PersianDate.ToPersian(q.DocDate), q.Deadline is { } d ? PersianDate.ToPersian(d) : null, q.Description,
            q.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items.GetValueOrDefault(l.ItemId);
                var r = l.RequestLineId is long rl ? requests.GetValueOrDefault(rl) : null;
                return new InquiryLineDto(l.RowNo, l.ItemId, i?.Code ?? "?", i?.Title ?? "?", i?.UnitTitle ?? "", l.Quantity, l.RequestLineId, r?.DocNo, r?.RequestId, l.WinnerId, l.Description);
            }).ToList(),
            q.Offers.OrderBy(o => o.Id).Select(o => new InquiryOfferDto(o.SupplierId, names.GetValueOrDefault(o.SupplierId, "?"), o.DeliveryDays, o.PaymentTerms, o.Description,
                q.Lines.OrderBy(l => l.RowNo).Select(l => o.Prices.FirstOrDefault(p => p.LineRowNo == l.RowNo)?.UnitPrice).ToList(),
                orders.Where(x => x.SupplierId == o.SupplierId).Select(x => new PurchaseDocDto(x.Id, x.DocNo, PersianDate.ToPersian(x.DocDate))).FirstOrDefault())).ToList());
    }

    public async Task<long> CreateAsync(SaveInquiryRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.InquiryCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:PurchaseInquiry", ct);
        var inquiry = new PurchaseInquiry((await db.Inquiries.MaxAsync(q => (int?)q.DocNo, ct) ?? 0) + 1, user.UserId, clock.GetUtcNow().UtcDateTime);
        await ApplyAsync(inquiry, r, [], [], [], ct);
        db.Add(inquiry);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return inquiry.Id;
    }

    public async Task UpdateAsync(long id, SaveInquiryRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.InquiryEdit);
        await using var tx = await uow.BeginAsync(ct);
        var inquiry = await LoadAsync(id, true, ct);
        await EnsureNoOrderAsync(inquiry, "اصلاح", ct);
        var items = inquiry.Lines.Select(l => l.ItemId).ToHashSet();
        var requests = inquiry.Lines.Where(l => l.RequestLineId is not null).Select(l => l.RequestLineId!.Value).ToHashSet();
        var suppliers = inquiry.Offers.Select(o => o.SupplierId).ToHashSet();
        inquiry.Clear();
        await db.SaveChangesAsync(ct); // پیشنهادهای قبلی پیش از درج تازه‌ها حذف شوند (هر فروشنده یک پیشنهاد)
        await ApplyAsync(inquiry, r, items, requests, suppliers, ct);
        inquiry.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.InquiryDelete);
        await using var tx = await uow.BeginAsync(ct);
        var inquiry = await LoadAsync(id, true, ct);
        await EnsureNoOrderAsync(inquiry, "حذف", ct);
        db.Remove(inquiry);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task EnsureNoOrderAsync(PurchaseInquiry inquiry, string action, CancellationToken ct)
    {
        if (await db.Orders.Where(o => o.InquiryId == inquiry.Id).Select(o => (int?)o.DocNo).FirstOrDefaultAsync(ct) is int order)
            throw new DomainException($"از استعلام {inquiry.DocNo:000000} سفارش خرید {order:000000} ثبت شده و {action} نمی‌شود.");
    }

    private async Task ApplyAsync(PurchaseInquiry inquiry, SaveInquiryRequest r, HashSet<int> items, HashSet<long> requests, HashSet<int> suppliers, CancellationToken ct)
    {
        await PurchaseItems.CheckAsync(db, r.Lines.Select(l => (l.ItemId, l.Quantity)).ToList(), items, ct);
        await PurchaseItems.CheckRequestsAsync(db, gate, r.Lines.Where(l => l.RequestLineId is not null).Select(l => (l.ItemId, l.RequestLineId!.Value)).ToList(), requests, ct);
        var ids = r.Offers.Select(o => o.SupplierId).ToList();
        var parties = await db.Parties.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var id in ids)
        {
            var party = parties.GetValueOrDefault(id) ?? throw new DomainException("یکی از فروشنده‌ها انتخاب نشده یا پیدا نشد.");
            if (!party.IsActive && !suppliers.Contains(id)) throw new DomainException($"شخص «{party.DisplayName}» غیرفعال است.");
        }
        inquiry.SetHeader(PersianDate.Parse(r.Date), string.IsNullOrWhiteSpace(r.Deadline) ? null : PersianDate.Parse(r.Deadline), r.Description);
        inquiry.SetContent(r.Lines.Select(l => new InquiryLineInput(l.ItemId, l.Quantity, l.RequestLineId, l.WinnerId, l.Description)).ToList(),
            r.Offers.Select(o => new InquiryOfferInput(o.SupplierId, o.DeliveryDays, o.PaymentTerms, o.Description, o.Prices)).ToList());
    }

    private async Task<PurchaseInquiry> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.Inquiries.Include(q => q.Lines).Include(q => q.Offers).ThenInclude(o => o.Prices).AsQueryable();
        var inquiry = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(q => q.Id == id, ct) ?? throw new NotFoundException($"استعلام با شناسه {id} پیدا نشد.");
        access.DemandOwner(inquiry.CreatedBy);
        return inquiry;
    }
}

// ---------- سفارش خرید ----------

public sealed record PurchaseOrderLineRequest(long? Id, int ItemId, decimal Quantity, decimal UnitPrice, decimal Discount = 0, decimal VatAmount = 0, string? Description = null, PackInput? Pack = null, long? RequestLineId = null);

public sealed record SavePurchaseOrderRequest(string Date, string? DeliveryDate, int SupplierId, int WarehouseId, long? InquiryId, string? SupplierRef, string? Description, string? Terms, List<PurchaseOrderLineRequest> Lines, short? CurrencyId = null, decimal? ExchangeRate = null);

public sealed record PurchaseOrderListItemDto(long Id, int DocNo, string Date, string? DeliveryDate, string SupplierName, string Warehouse, string? SupplierRef, decimal Total, OrderProgress Progress, decimal Percent, bool Late, string? Description, string? Currency = null);

public sealed record PurchaseOrderLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, PackInput? Pack, string? PackUnit,
    decimal UnitPrice, decimal Discount, decimal Amount, decimal VatAmount, string? Description, long? RequestLineId, int? RequestNo, long? RequestId, decimal Done, decimal Remaining);

public sealed record PurchaseOrderDto(long Id, int DocNo, string Date, string? DeliveryDate, int SupplierId, string SupplierName, int WarehouseId, string? Warehouse, long? InquiryId, int? InquiryNo, string? SupplierRef,
    OrderStatus Status, OrderProgress Progress, string? CloseReason, decimal GrossAmount, decimal DiscountAmount, decimal VatAmount, decimal Total, string? Description, string? Terms,
    List<PurchaseOrderLineDto> Lines, List<PurchaseDocDto> Receipts, List<PurchaseDocDto> Invoices)
{
    /// <summary>خالی = ریالی؛ وگرنه همه مبلغ‌ها به این ارز است.</summary>
    public short? CurrencyId { get; init; }
    public string? Currency { get; init; }
    public decimal? ExchangeRate { get; init; }
    public List<PurchaseDocDto> Imports { get; init; } = [];
}

/// <summary>سفارش خرید: رسید خرید از روی آن پر می‌شود و فی فاکتور خرید از آن پیشنهاد می‌شود. سند حسابداری ندارد.</summary>
public class PurchaseOrderService(IPurchasesDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IItemPacks packs, IProcessGate gate, ICurrencies currencies)
{
    private DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));

    /// <param name="openOnly">فقط سفارش‌هایی که هنوز نرسیده دارند.</param>
    public async Task<List<PurchaseOrderListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, bool openOnly, CancellationToken ct, int? latest = null)
    {
        access.Demand(PurchasePermissions.OrderView);
        var query = db.Orders.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(o => o.CreatedBy == access.UserId);
        if (!string.IsNullOrWhiteSpace(fromDate)) { var f = PersianDate.Parse(fromDate); query = query.Where(o => o.DocDate >= f); }
        if (!string.IsNullOrWhiteSpace(toDate)) { var t = PersianDate.Parse(toDate); query = query.Where(o => o.DocDate <= t); }
        if (openOnly) query = query.Where(o => o.Status == OrderStatus.Open && db.OrderLines.Any(l => l.OrderId == o.Id && l.Remaining > 0));
        var rows = await query.OrderByDescending(o => o.DocDate).ThenByDescending(o => o.DocNo).Take(latest ?? int.MaxValue).Select(o => new
        {
            o.Id, o.DocNo, o.DocDate, o.DeliveryDate, o.SupplierRef, o.Status, Total = o.GrossAmount - o.DiscountAmount + o.VatAmount, o.Description, o.WarehouseId, o.CurrencyId,
            Supplier = db.Parties.Where(p => p.Id == o.SupplierId).Select(p => p.DisplayName).FirstOrDefault(), Warehouse = db.Warehouses.Where(w => w.Id == o.WarehouseId).Select(w => w.Title).FirstOrDefault(),
        }).ToListAsync(ct);
        rows = rows.Where(r => access.CanUse(ScopeKind.Warehouse, r.WarehouseId)).ToList();
        term = PersianText.NormalizeOrNull(term);
        if (term is not null) rows = rows.Where(r => (r.Supplier ?? "").Contains(term) || (r.Description ?? "").Contains(term) || (r.SupplierRef ?? "").Contains(term) || r.DocNo.ToString() == term).ToList();
        var names = rows.Any(r => r.CurrencyId is not null) ? (await currencies.ListAsync(ct)).ToDictionary(c => c.Id, c => c.Title) : [];
        var ids = rows.Select(r => r.Id).ToList();
        var lines = (await db.OrderLines.Where(l => rows.Count > 500 || ids.Contains(l.OrderId)).Select(l => new { l.OrderId, l.Quantity, l.Done }).ToListAsync(ct)).ToLookup(l => l.OrderId);
        return rows.Select(r =>
        {
            var own = lines[r.Id].Select(l => (l.Quantity, l.Done)).ToList();
            var progress = OrderProgresses.Of(r.Status, own);
            return new PurchaseOrderListItemDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.DeliveryDate is { } d ? PersianDate.ToPersian(d) : null, r.Supplier ?? "?", r.Warehouse ?? "?", r.SupplierRef, r.Total, progress,
                own.Count == 0 ? 0 : Math.Round(own.Average(l => Math.Min(l.Done / l.Quantity, 1)) * 100, 0), progress is OrderProgress.None or OrderProgress.Partial && r.DeliveryDate < Today, r.Description, r.CurrencyId is short c ? names.GetValueOrDefault(c, "?") : null);
        }).ToList();
    }

    public async Task<PurchaseOrderDto> GetAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.OrderView);
        var o = await LoadAsync(id, false, ct);
        var progress = await db.OrderLines.Where(l => l.OrderId == id).ToDictionaryAsync(l => l.LineId, ct);
        var ids = o.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var units = await db.Units.ToDictionaryAsync(u => u.Id, u => u.Title, ct);
        var requestIds = o.Lines.Where(l => l.RequestLineId is not null).Select(l => l.RequestLineId!.Value).ToList();
        var requests = await db.RequestLines.Where(l => requestIds.Contains(l.LineId)).ToDictionaryAsync(l => l.LineId, ct);
        var lineIds = o.Lines.Select(l => l.Id).ToList();
        var stock = await db.StockLines.Where(s => s.PurchaseOrderLineId != null && lineIds.Contains(s.PurchaseOrderLineId.Value)).Select(s => new { s.Id, s.DocId, s.DocNo, s.DocDate }).ToListAsync(ct);
        var stockIds = stock.Select(s => s.Id).ToList();
        var invoices = await db.PurchaseInvoices.Where(i => i.Lines.Any(l => l.ReceiptLineId != null && stockIds.Contains(l.ReceiptLineId.Value))).OrderBy(i => i.DocNo).Select(i => new { i.Id, i.DocNo, i.DocDate }).ToListAsync(ct);
        return new PurchaseOrderDto(o.Id, o.DocNo, PersianDate.ToPersian(o.DocDate), o.DeliveryDate is { } d ? PersianDate.ToPersian(d) : null, o.SupplierId,
            await db.Parties.Where(p => p.Id == o.SupplierId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? "?", o.WarehouseId, await db.Warehouses.Where(w => w.Id == o.WarehouseId).Select(w => w.Title).FirstOrDefaultAsync(ct),
            o.InquiryId, o.InquiryId is long q ? await db.Inquiries.Where(x => x.Id == q).Select(x => (int?)x.DocNo).FirstOrDefaultAsync(ct) : null, o.SupplierRef, o.Status,
            OrderProgresses.Of(o.Status, progress.Values.Select(p => (p.Quantity, p.Done)).ToList()), o.CloseReason, o.GrossAmount, o.DiscountAmount, o.VatAmount, o.Total, o.Description, o.Terms,
            o.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items.GetValueOrDefault(l.ItemId);
                var p = progress.GetValueOrDefault(l.Id);
                var r = l.RequestLineId is long rl ? requests.GetValueOrDefault(rl) : null;
                return new PurchaseOrderLineDto(l.Id, l.RowNo, l.ItemId, i?.Code ?? "?", i?.Title ?? "?", i?.UnitTitle ?? "", l.Quantity, l.PackUnitId is short u ? new PackInput(u, l.PackQuantity!.Value) : null,
                    l.PackUnitId is short pu ? units.GetValueOrDefault(pu) : null, l.UnitPrice, l.Discount, l.Amount, l.VatAmount, l.Description, l.RequestLineId, r?.DocNo, r?.RequestId, p?.Done ?? 0, p?.Remaining ?? 0);
            }).ToList(),
            stock.DistinctBy(s => s.DocId).OrderBy(s => s.DocNo).Select(s => new PurchaseDocDto(s.DocId, s.DocNo, PersianDate.ToPersian(s.DocDate))).ToList(),
            invoices.Select(i => new PurchaseDocDto(i.Id, i.DocNo, PersianDate.ToPersian(i.DocDate))).ToList())
        {
            CurrencyId = o.CurrencyId, Currency = o.CurrencyId is short c ? (await currencies.DemandAsync(c, true, ct)).Title : null, ExchangeRate = o.ExchangeRate,
            Imports = (await db.ImportFiles.Where(f => f.OrderId == id).OrderBy(f => f.DocNo).Select(f => new { f.Id, f.DocNo, f.DocDate }).ToListAsync(ct)).Select(f => new PurchaseDocDto(f.Id, f.DocNo, PersianDate.ToPersian(f.DocDate))).ToList(),
        };
    }

    public async Task<long> CreateAsync(SavePurchaseOrderRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.OrderCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:PurchaseOrder", ct);
        var order = new PurchaseOrder((await db.Orders.MaxAsync(o => (int?)o.DocNo, ct) ?? 0) + 1, user.UserId, clock.GetUtcNow().UtcDateTime);
        await ApplyAsync(order, r, new Dictionary<long, decimal>(), ct);
        db.Add(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return order.Id;
    }

    public async Task UpdateAsync(long id, SavePurchaseOrderRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.OrderEdit);
        await using var tx = await uow.BeginAsync(ct);
        var order = await LoadAsync(id, true, ct);
        if (order.Status == OrderStatus.Closed) throw new DomainException("سفارش بسته اصلاح نمی‌شود؛ اول «دوباره باز» کنید.");
        var done = await db.OrderLines.Where(l => l.OrderId == id && l.Done > 0).ToDictionaryAsync(l => l.LineId, l => l.Done, ct);
        if (done.Count > 0 && order.SupplierId != r.SupplierId) throw new DomainException("بخشی از این سفارش رسیده است و فروشنده‌اش عوض نمی‌شود.");
        await ApplyAsync(order, r, done, ct);
        order.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.OrderDelete);
        await using var tx = await uow.BeginAsync(ct);
        var order = await LoadAsync(id, true, ct);
        if (await db.OrderLines.AnyAsync(l => l.OrderId == id && l.Done > 0, ct)) throw new DomainException($"بخشی از سفارش خرید {order.DocNo:000000} رسیده است و حذف نمی‌شود؛ برای بی‌اثر کردن باقی‌مانده، سفارش را ببندید.");
        if (await db.ImportFiles.Where(f => f.OrderId == id).Select(f => (int?)f.DocNo).FirstOrDefaultAsync(ct) is int import) throw new DomainException($"برای این سفارش پرونده خرید خارجی {import:000000} ثبت شده است و حذف نمی‌شود.");
        db.Remove(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>باقی‌مانده دیگر نمی‌رسد: از «در راه» کم و درخواستش دوباره قابل سفارش می‌شود.</summary>
    public async Task CloseAsync(long id, string? reason, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.OrderEdit);
        var order = await LoadAsync(id, true, ct);
        order.Close(reason);
        await db.SaveChangesAsync(ct);
    }

    public async Task ReopenAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.OrderEdit);
        var order = await LoadAsync(id, true, ct);
        order.Reopen();
        await db.SaveChangesAsync(ct);
    }

    private async Task ApplyAsync(PurchaseOrder order, SavePurchaseOrderRequest r, IReadOnlyDictionary<long, decimal> done, CancellationToken ct)
    {
        var supplier = await db.Parties.FirstOrDefaultAsync(p => p.Id == r.SupplierId, ct) ?? throw new DomainException("فروشنده انتخاب نشده یا پیدا نشد.");
        if (!supplier.IsActive && supplier.Id != order.SupplierId) throw new DomainException($"شخص «{supplier.DisplayName}» غیرفعال است.");
        var warehouse = await db.Warehouses.FirstOrDefaultAsync(w => w.Id == r.WarehouseId, ct) ?? throw new DomainException("انبار تحویل را انتخاب کنید.");
        if (!warehouse.IsActive && warehouse.Id != order.WarehouseId) throw new DomainException($"انبار «{warehouse.Title}» غیرفعال است.");
        access.DemandScope(ScopeKind.Warehouse, warehouse.Id);
        var items = await PurchaseItems.CheckAsync(db, r.Lines.Select(l => (l.ItemId, l.Quantity)).ToList(), order.Lines.Select(l => l.ItemId).ToHashSet(), ct);
        if (r.CurrencyId is short currency)
        {
            await currencies.DemandAsync(currency, currency == order.CurrencyId, ct);
            if (r.Lines.Any(l => l.VatAmount != 0)) throw new DomainException("سفارش ارزی ارزش افزوده ندارد؛ ارزش افزوده واردات در گمرک و با پرونده خرید خارجی ثبت می‌شود.");
        }
        for (var i = 0; i < r.Lines.Count; i++)
            if (r.Lines[i].VatAmount != 0 && items[r.Lines[i].ItemId].VatExempt) throw new DomainException($"ردیف {i + 1}: «{items[r.Lines[i].ItemId].Title}» معاف از ارزش افزوده است.");
        await packs.DemandAsync(r.Lines.Select(l => (l.ItemId, l.Quantity, l.Pack)).ToList(), ct);
        await PurchaseItems.CheckRequestsAsync(db, gate, r.Lines.Where(l => l.RequestLineId is not null).Select(l => (l.ItemId, l.RequestLineId!.Value)).ToList(),
            order.Lines.Where(l => l.RequestLineId is not null).Select(l => l.RequestLineId!.Value).ToHashSet(), ct);
        if (r.InquiryId is long q)
        {
            if (!await db.Inquiries.AnyAsync(x => x.Id == q && x.Offers.Any(o => o.SupplierId == supplier.Id), ct)) throw new DomainException($"«{supplier.DisplayName}» در این استعلام پیشنهاد ندارد.");
            if (await db.Orders.Where(o => o.InquiryId == q && o.SupplierId == supplier.Id && o.Id != order.Id).Select(o => (int?)o.DocNo).FirstOrDefaultAsync(ct) is int other)
                throw new DomainException($"از این استعلام برای «{supplier.DisplayName}» قبلاً سفارش {other:000000} ثبت شده است.");
            if (order.InquiryId != q) await gate.DemandApprovedAsync("PurchaseInquiry", q, ct);
        }
        order.SetHeader(PersianDate.Parse(r.Date), string.IsNullOrWhiteSpace(r.DeliveryDate) ? null : PersianDate.Parse(r.DeliveryDate), supplier.Id, warehouse.Id, r.InquiryId, r.SupplierRef, r.Description, r.Terms);
        order.SetCurrency(r.CurrencyId, r.ExchangeRate);
        order.SetLines(r.Lines.Select(l => new OrderLineInput(l.Id, l.ItemId, l.Quantity, l.UnitPrice, l.Discount, l.VatAmount, l.Description, l.Pack, l.RequestLineId)).ToList(), done);
    }

    private async Task<PurchaseOrder> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.Orders.Include(o => o.Lines).AsQueryable();
        var order = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException($"سفارش خرید با شناسه {id} پیدا نشد.");
        access.DemandOwner(order.CreatedBy);
        access.DemandScope(ScopeKind.Warehouse, order.WarehouseId);
        return order;
    }
}
