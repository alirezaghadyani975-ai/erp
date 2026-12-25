using Erp.Inventory.Contracts;
using Erp.Purchases.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Purchases.Application;

public sealed record PurchaseRequestLineRequest(long? Id, int ItemId, decimal Quantity, string? Description = null, PackInput? Pack = null);

public sealed record SavePurchaseRequestRequest(string Date, int? RequesterId, int? CenterId, string? NeededBy, string? Description, List<PurchaseRequestLineRequest> Lines);

public sealed record PurchaseRequestListItemDto(long Id, int DocNo, string Date, string? NeededBy, string? Requester, string? Center, int LineCount, OrderProgress Progress, bool Late, string? Description);

/// <param name="Ordered">مقدار سفارش‌شده در سفارش‌های خرید.</param>
/// <param name="Linked">در استعلام یا سفارش آمده است و حذف نمی‌شود.</param>
public sealed record PurchaseRequestLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, PackInput? Pack, string? PackUnit, string? Description, decimal Ordered, decimal Remaining, bool Linked);

public sealed record PurchaseDocDto(long Id, int DocNo, string Date, string? Party = null);

public sealed record PurchaseRequestDto(long Id, int DocNo, string Date, int? RequesterId, string? Requester, int? CenterId, string? Center, string? NeededBy, OrderStatus Status, OrderProgress Progress, string? CloseReason, string? Description,
    List<PurchaseRequestLineDto> Lines, List<PurchaseDocDto> Inquiries, List<PurchaseDocDto> Orders);

/// <summary>ردیف مانده‌دار درخواست خرید برای استعلام یا سفارش.</summary>
public sealed record OpenRequestLineDto(long LineId, long RequestId, int RequestNo, string RequestDate, string? NeededBy, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Remaining, string? Description);

/// <param name="Mine">خود کاربر جاری.</param>
public sealed record RequesterDto(int Id, string Title, bool Active, bool Mine);

/// <summary>آخرین خرید یک کالا.</summary>
/// <param name="UnitPrice">فی فاکتور، پیش از تخفیف.</param>
public sealed record LastPurchaseDto(int ItemId, decimal UnitPrice, string Date, int SupplierId, string Supplier);

/// <summary>کالایی که موجودی و سفارش‌های در راهش برای سفارش‌های فروش و نقطه سفارش کافی نیست.</summary>
public sealed record PurchaseSuggestionDto(int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal OnHand, decimal Demand, decimal MinStock, decimal OnOrder, decimal Requested, decimal Suggested, LastPurchaseDto? Last);

/// <summary>درخواست خرید و پیشنهاد خرید.</summary>
public class PurchaseRequestService(IPurchasesDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IItemPacks packs)
{
    private DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));

    /// <param name="openOnly">فقط درخواست‌هایی که هنوز سفارش نشده دارند.</param>
    public async Task<List<PurchaseRequestListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, bool openOnly, CancellationToken ct, int? latest = null)
    {
        access.Demand(PurchasePermissions.RequestView);
        var query = db.Requests.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(r => r.CreatedBy == access.UserId);
        if (!string.IsNullOrWhiteSpace(fromDate)) { var f = PersianDate.Parse(fromDate); query = query.Where(r => r.DocDate >= f); }
        if (!string.IsNullOrWhiteSpace(toDate)) { var t = PersianDate.Parse(toDate); query = query.Where(r => r.DocDate <= t); }
        if (openOnly) query = query.Where(r => db.RequestLines.Any(l => l.RequestId == r.Id && l.Remaining > 0));
        var rows = await query.OrderByDescending(r => r.DocDate).ThenByDescending(r => r.DocNo).Take(latest ?? int.MaxValue).Select(r => new
        {
            r.Id, r.DocNo, r.DocDate, r.NeededBy, r.Status, r.Description, Count = r.Lines.Count,
            Requester = db.Employees.Where(e => e.Id == r.RequesterId).Select(e => e.Title).FirstOrDefault(),
            Center = db.Centers.Where(c => c.Id == r.CenterId).Select(c => c.Title).FirstOrDefault(),
        }).ToListAsync(ct);
        term = PersianText.NormalizeOrNull(term);
        if (term is not null) rows = rows.Where(r => (r.Requester ?? "").Contains(term) || (r.Center ?? "").Contains(term) || (r.Description ?? "").Contains(term) || r.DocNo.ToString() == term).ToList();
        var ids = rows.Select(r => r.Id).ToList();
        var lines = (await db.RequestLines.Where(l => rows.Count > 500 || ids.Contains(l.RequestId)).Select(l => new { l.RequestId, l.Quantity, l.Ordered }).ToListAsync(ct)).ToLookup(l => l.RequestId);
        return rows.Select(r =>
        {
            var progress = OrderProgresses.Of(r.Status, lines[r.Id].Select(l => (l.Quantity, l.Ordered)).ToList());
            return new PurchaseRequestListItemDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.NeededBy is { } d ? PersianDate.ToPersian(d) : null, r.Requester, r.Center, r.Count, progress,
                progress is OrderProgress.None or OrderProgress.Partial && r.NeededBy < Today, r.Description);
        }).ToList();
    }

    public async Task<PurchaseRequestDto> GetAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestView);
        var r = await LoadAsync(id, false, ct);
        var progress = await db.RequestLines.Where(l => l.RequestId == id).ToDictionaryAsync(l => l.LineId, ct);
        var ids = r.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var units = await db.Units.ToDictionaryAsync(u => u.Id, u => u.Title, ct);
        var lineIds = r.Lines.Select(l => l.Id).ToList();
        var inquiries = await db.Inquiries.Where(q => q.Lines.Any(l => l.RequestLineId != null && lineIds.Contains(l.RequestLineId.Value))).OrderBy(q => q.DocNo).Select(q => new { q.Id, q.DocNo, q.DocDate }).ToListAsync(ct);
        var orders = await db.Orders.Where(o => o.Lines.Any(l => l.RequestLineId != null && lineIds.Contains(l.RequestLineId.Value))).OrderBy(o => o.DocNo)
            .Select(o => new { o.Id, o.DocNo, o.DocDate, Party = db.Parties.Where(p => p.Id == o.SupplierId).Select(p => p.DisplayName).FirstOrDefault() }).ToListAsync(ct);
        var linked = await LinkedAsync(id, ct);
        return new PurchaseRequestDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.RequesterId, await db.Employees.Where(e => e.Id == r.RequesterId).Select(e => e.Title).FirstOrDefaultAsync(ct),
            r.CenterId, await db.Centers.Where(c => c.Id == r.CenterId).Select(c => c.Title).FirstOrDefaultAsync(ct), r.NeededBy is { } d ? PersianDate.ToPersian(d) : null, r.Status,
            OrderProgresses.Of(r.Status, progress.Values.Select(p => (p.Quantity, p.Ordered)).ToList()), r.CloseReason, r.Description,
            r.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items.GetValueOrDefault(l.ItemId);
                var p = progress.GetValueOrDefault(l.Id);
                return new PurchaseRequestLineDto(l.Id, l.RowNo, l.ItemId, i?.Code ?? "?", i?.Title ?? "?", i?.UnitTitle ?? "", l.Quantity, l.PackUnitId is short u ? new PackInput(u, l.PackQuantity!.Value) : null,
                    l.PackUnitId is short pu ? units.GetValueOrDefault(pu) : null, l.Description, p?.Ordered ?? 0, p?.Remaining ?? 0, linked.Contains(l.Id));
            }).ToList(),
            inquiries.Select(q => new PurchaseDocDto(q.Id, q.DocNo, PersianDate.ToPersian(q.DocDate))).ToList(), orders.Select(o => new PurchaseDocDto(o.Id, o.DocNo, PersianDate.ToPersian(o.DocDate), o.Party)).ToList());
    }

    /// <summary>کارمندان برای «درخواست‌کننده»؛ فقط نام، بی‌نیاز به مجوز پرونده پرسنلی.</summary>
    public async Task<List<RequesterDto>> RequestersAsync(CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestView);
        return (await db.Employees.ToListAsync(ct)).OrderBy(e => e.Title, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("fa-IR"), false)).Select(e => new RequesterDto(e.Id, e.Title, e.IsActive, e.UserId == user.UserId)).ToList();
    }

    /// <summary>ردیف‌های سفارش‌نشده درخواست‌های خرید: یک درخواست یا همه (برای استعلام و سفارش خرید).</summary>
    public async Task<List<OpenRequestLineDto>> OpenLinesAsync(long? requestId, CancellationToken ct)
    {
        access.DemandAny(PurchasePermissions.RequestView, PurchasePermissions.InquiryCreate, PurchasePermissions.InquiryEdit, PurchasePermissions.OrderCreate, PurchasePermissions.OrderEdit);
        var lines = await db.RequestLines.Where(l => l.Remaining > 0 && (requestId == null || l.RequestId == requestId)).OrderBy(l => l.DocDate).ThenBy(l => l.DocNo).ThenBy(l => l.RowNo).ToListAsync(ct);
        var ids = lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        return lines.Select(l =>
        {
            var i = items.GetValueOrDefault(l.ItemId);
            return new OpenRequestLineDto(l.LineId, l.RequestId, l.DocNo, PersianDate.ToPersian(l.DocDate), l.NeededBy is { } d ? PersianDate.ToPersian(d) : null, l.RowNo, l.ItemId, i?.Code ?? "?", i?.Title ?? "?", i?.UnitTitle ?? "", l.Remaining, l.Description);
        }).ToList();
    }

    public async Task<long> CreateAsync(SavePurchaseRequestRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:PurchaseRequest", ct);
        var request = new PurchaseRequest((await db.Requests.MaxAsync(x => (int?)x.DocNo, ct) ?? 0) + 1, user.UserId, clock.GetUtcNow().UtcDateTime);
        await ApplyAsync(request, r, new Dictionary<long, decimal>(), new HashSet<long>(), ct);
        db.Add(request);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return request.Id;
    }

    public async Task UpdateAsync(long id, SavePurchaseRequestRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestEdit);
        await using var tx = await uow.BeginAsync(ct);
        var request = await LoadAsync(id, true, ct);
        if (request.Status == OrderStatus.Closed) throw new DomainException("درخواست بسته اصلاح نمی‌شود؛ اول «دوباره باز» کنید.");
        var ordered = await db.RequestLines.Where(l => l.RequestId == id && l.Ordered > 0).ToDictionaryAsync(l => l.LineId, l => l.Ordered, ct);
        await ApplyAsync(request, r, ordered, await LinkedAsync(id, ct), ct);
        request.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestDelete);
        await using var tx = await uow.BeginAsync(ct);
        var request = await LoadAsync(id, true, ct);
        if ((await LinkedAsync(id, ct)).Count > 0) throw new DomainException($"درخواست خرید {request.DocNo:000000} در استعلام یا سفارش خرید آمده است و حذف نمی‌شود؛ برای بی‌اثر کردن باقی‌مانده، آن را ببندید.");
        db.Remove(request);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task CloseAsync(long id, string? reason, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestEdit);
        var request = await LoadAsync(id, true, ct);
        request.Close(reason);
        await db.SaveChangesAsync(ct);
    }

    public async Task ReopenAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestEdit);
        var request = await LoadAsync(id, true, ct);
        request.Reopen();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// کالاهایی که باید خرید: تعهد فروش + نقطه سفارش − موجودی − در راه − درخواست‌شده. موجودی جمع همه انبارهاست، پس کاربر محدود به چند انبار آن را نمی‌بیند.
    /// </summary>
    public async Task<List<PurchaseSuggestionDto>> SuggestionsAsync(CancellationToken ct)
    {
        access.Demand(PurchasePermissions.RequestCreate);
        if (access.Allowed(ScopeKind.Warehouse) is not null) throw new DomainException("پیشنهاد خرید از جمع موجودی همه انبارها حساب می‌شود و برای کاربر محدود به چند انبار در دسترس نیست.");
        var rows = await db.Supply.Where(s => s.Demand + s.MinStock - s.OnHand - s.OnOrder - s.Requested > 0)
            .Join(db.Items.Where(i => i.IsActive && i.CanPurchase), s => s.ItemId, i => i.Id, (s, i) => new { S = s, i.Code, i.Title, i.UnitTitle }).OrderBy(x => x.Code).ToListAsync(ct);
        var last = await LastAsync(rows.Select(r => r.S.ItemId).ToList(), null, ct);
        return rows.Select(r => new PurchaseSuggestionDto(r.S.ItemId, r.Code, r.Title, r.UnitTitle, r.S.OnHand, r.S.Demand, r.S.MinStock, r.S.OnOrder, r.S.Requested,
            r.S.Demand + r.S.MinStock - r.S.OnHand - r.S.OnOrder - r.S.Requested, last.GetValueOrDefault(r.S.ItemId))).ToList();
    }

    /// <summary>آخرین فی خرید کالاها (بدون فهرست: همه)؛ با supplierId فقط از همان فروشنده.</summary>
    public async Task<Dictionary<int, LastPurchaseDto>> LastPurchasesAsync(List<int>? itemIds, int? supplierId, CancellationToken ct)
    {
        access.DemandAny(PurchasePermissions.InvoiceView, PurchasePermissions.InquiryView, PurchasePermissions.OrderView);
        return await LastAsync(itemIds, supplierId, ct);
    }

    private async Task<Dictionary<int, LastPurchaseDto>> LastAsync(List<int>? itemIds, int? supplierId, CancellationToken ct)
    {
        var ids = itemIds?.Distinct().ToList() ?? [];
        if (itemIds is { Count: 0 }) return [];
        var rows = await db.PurchaseInvoices.Where(i => supplierId == null || i.SupplierId == supplierId)
            .SelectMany(i => i.Lines.Where(l => itemIds == null || ids.Contains(l.ItemId)).Select(l => new { l.ItemId, l.UnitPrice, i.DocDate, i.DocNo, l.RowNo, i.SupplierId }))
            .GroupBy(x => x.ItemId).Select(g => g.OrderByDescending(x => x.DocDate).ThenByDescending(x => x.DocNo).ThenByDescending(x => x.RowNo).First()).ToListAsync(ct);
        var parties = rows.Select(r => r.SupplierId).Distinct().ToList();
        var names = await db.Parties.Where(p => parties.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        return rows.ToDictionary(r => r.ItemId, r => new LastPurchaseDto(r.ItemId, r.UnitPrice, PersianDate.ToPersian(r.DocDate), r.SupplierId, names.GetValueOrDefault(r.SupplierId, "?")));
    }

    /// <summary>ردیف‌های این درخواست که در استعلام یا سفارش خرید آمده‌اند.</summary>
    private async Task<HashSet<long>> LinkedAsync(long requestId, CancellationToken ct)
    {
        var ids = await db.RequestLines.Where(l => l.RequestId == requestId).Select(l => l.LineId).ToListAsync(ct);
        var inquiries = await db.Inquiries.SelectMany(q => q.Lines).Where(l => l.RequestLineId != null && ids.Contains(l.RequestLineId.Value)).Select(l => l.RequestLineId!.Value).ToListAsync(ct);
        var orders = await db.Orders.SelectMany(o => o.Lines).Where(l => l.RequestLineId != null && ids.Contains(l.RequestLineId.Value)).Select(l => l.RequestLineId!.Value).ToListAsync(ct);
        return [.. inquiries, .. orders];
    }

    private async Task ApplyAsync(PurchaseRequest request, SavePurchaseRequestRequest r, IReadOnlyDictionary<long, decimal> ordered, IReadOnlySet<long> linked, CancellationToken ct)
    {
        await PurchaseItems.CheckAsync(db, r.Lines.Select(l => (l.ItemId, l.Quantity)).ToList(), request.Lines.Select(l => l.ItemId).ToHashSet(), ct);
        await packs.DemandAsync(r.Lines.Select(l => (l.ItemId, l.Quantity, l.Pack)).ToList(), ct);
        if (r.RequesterId is int e && !await db.Employees.AnyAsync(x => x.Id == e, ct)) throw new DomainException("درخواست‌کننده پیدا نشد.");
        if (r.CenterId is int c && !await db.Centers.AnyAsync(x => x.Id == c, ct)) throw new DomainException("مرکز هزینه پیدا نشد.");
        request.SetHeader(PersianDate.Parse(r.Date), r.RequesterId, r.CenterId, string.IsNullOrWhiteSpace(r.NeededBy) ? null : PersianDate.Parse(r.NeededBy), r.Description);
        request.SetLines(r.Lines.Select(l => new RequestLineInput(l.Id, l.ItemId, l.Quantity, l.Description, l.Pack)).ToList(), ordered, linked);
    }

    private async Task<PurchaseRequest> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.Requests.Include(r => r.Lines).AsQueryable();
        var request = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException($"درخواست خرید با شناسه {id} پیدا نشد.");
        access.DemandOwner(request.CreatedBy);
        return request;
    }
}

/// <summary>کنترل مشترک کالای ردیف‌های درخواست، استعلام و سفارش خرید.</summary>
internal static class PurchaseItems
{
    public static async Task<Dictionary<int, ItemRef>> CheckAsync(IPurchasesDbContext db, List<(int ItemId, decimal Quantity)> lines, HashSet<int> previous, CancellationToken ct)
    {
        var ids = lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var row = 0;
        foreach (var l in lines)
        {
            row++;
            var item = items.GetValueOrDefault(l.ItemId) ?? throw new DomainException($"ردیف {row}: کالا انتخاب نشده یا پیدا نشد.");
            if (!item.IsActive && !previous.Contains(item.Id)) throw new DomainException($"ردیف {row}: «{item.Title}» غیرفعال است.");
            if (item.Kind == ItemKind.Service) throw new DomainException($"ردیف {row}: «{item.Title}» خدمت است؛ خرید خدمت را با «شناسایی هزینه» ثبت کنید.");
            if (!item.CanPurchase) throw new DomainException($"ردیف {row}: «{item.Title}» از نوعی است که خریدنی نیست.");
            if (item.AssetTypeId is not null && l.Quantity != Math.Floor(l.Quantity)) throw new DomainException($"ردیف {row}: مقدار «{item.Title}» (دارایی ثابت) باید عدد صحیح باشد.");
        }
        return items;
    }

    /// <summary>ردیف‌های درخواستی که تازه وصل می‌شوند باید باز، تأییدشده و مال همان کالا باشند.</summary>
    /// <param name="lines">فقط ردیف‌های دارای درخواست.</param>
    public static async Task CheckRequestsAsync(IPurchasesDbContext db, IProcessGate gate, List<(int ItemId, long RequestLineId)> lines, HashSet<long> previous, CancellationToken ct)
    {
        var ids = lines.Select(l => l.RequestLineId).Distinct().ToList();
        if (ids.Count == 0) return;
        var requests = await db.RequestLines.Where(l => ids.Contains(l.LineId)).ToDictionaryAsync(l => l.LineId, ct);
        foreach (var l in lines)
        {
            var r = requests.GetValueOrDefault(l.RequestLineId) ?? throw new DomainException("ردیف درخواست خرید پیدا نشد؛ شاید درخواست عوض شده است.");
            if (r.ItemId != l.ItemId) throw new DomainException($"کالای یکی از ردیف‌ها با ردیف {r.RowNo} درخواست خرید {r.DocNo:000000} یکی نیست.");
            if (!previous.Contains(r.LineId) && r.Status == OrderStatus.Closed) throw new DomainException($"درخواست خرید {r.DocNo:000000} بسته شده است.");
        }
        foreach (var id in requests.Values.Where(r => !previous.Contains(r.LineId)).Select(r => r.RequestId).Distinct()) await gate.DemandApprovedAsync("PurchaseRequest", id, ct);
    }
}

/// <summary>درخواست خریدی که وقتش گذشته و سفارش نشده، و سفارش خریدی که نرسیده است.</summary>
public class PurchaseReminders(IPurchasesDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string LateOrder = "pur.order.late", LateRequest = "pur.request.late";

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(PurchasePermissions.OrderView)) yield return new(LateOrder, "سفارش خرید نرسیده");
            if (access.Has(PurchasePermissions.RequestView)) yield return new(LateRequest, "درخواست خرید سفارش‌نشده");
        }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));
        var own = access.OwnDocsOnly ? access.UserId : (int?)null;
        var result = new List<Reminder>();
        if (access.Has(PurchasePermissions.OrderView))
        {
            var allowed = access.Allowed(ScopeKind.Warehouse)?.ToList();
            var count = await db.Orders.CountAsync(o => o.Status == OrderStatus.Open && o.DeliveryDate < today && (own == null || o.CreatedBy == own) && (allowed == null || allowed.Contains(o.WarehouseId))
                && db.OrderLines.Any(l => l.OrderId == o.Id && l.Remaining > 0), ct);
            if (count > 0) result.Add(new(LateOrder, $"تاریخ تحویل {count} سفارش خرید گذشته و هنوز کامل نرسیده است.", "/purchases/orders?open=true", true));
        }
        if (access.Has(PurchasePermissions.RequestView))
        {
            var count = await db.Requests.CountAsync(r => r.Status == OrderStatus.Open && r.NeededBy < today && (own == null || r.CreatedBy == own) && db.RequestLines.Any(l => l.RequestId == r.Id && l.Remaining > 0), ct);
            if (count > 0) result.Add(new(LateRequest, $"تاریخ نیاز {count} درخواست خرید گذشته و هنوز کامل سفارش داده نشده است.", "/purchases/requests?open=true", true));
        }
        return result;
    }
}
