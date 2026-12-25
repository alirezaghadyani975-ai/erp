using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <param name="Counted">تعداد کالاهای شمرده‌شده.</param>
/// <param name="Differences">بسته: تعداد کالاهای دارای اختلاف؛ باز: null.</param>
public sealed record StockCountListItemDto(long Id, int DocNo, string Date, string Warehouse, StockCountStatus Status, int LineCount, int Counted, int? Differences, string? Description);

/// <param name="Book">موجودی سیستم در پایان روز شمارش (بسته: همان عدد هنگام بستن).</param>
/// <param name="Amount">مبلغ اختلاف بعد از محاسبه بهای ماه؛ کسری منفی.</param>
public sealed record StockCountLineDto(int ItemId, string ItemCode, string ItemTitle, string UnitTitle, string GroupTitle, decimal? Count1, decimal? Count2, decimal? Count3, decimal? SurplusPrice,
    string? Note, decimal Book, decimal? Amount, LineLotDto? Lot = null);

public sealed record StockCountDocDto(long Id, StockDocType Type, int DocNo);

public sealed record StockCountDto(long Id, int DocNo, string Date, int WarehouseId, string Warehouse, StockCountStatus Status, string? Description, string? ClosedAt,
    List<StockCountLineDto> Lines, List<StockCountDocDto> Docs);

/// <param name="Lot">کالای سری‌دار: سری شمرده‌شده؛ شماره تازه، سری تازه می‌سازد.</param>
public sealed record StockCountLineRequest(int ItemId, decimal? Count1, decimal? Count2 = null, decimal? Count3 = null, decimal? SurplusPrice = null, string? Note = null, LotInput? Lot = null);

public sealed record SaveStockCountRequest(string Date, int WarehouseId, string? Description, List<StockCountLineRequest> Lines);

public sealed record StockCountResultDto(int Surplus, int Shortage);

/// <summary>
/// انبارگردانی: شمارش یک انبار در پایان یک روز. تا «بستن» هیچ اثری روی موجودی ندارد؛ بستن اختلاف را با رسید اضافی و حواله کسری
/// همان تاریخ می‌زند و «باز کردن دوباره» همان سندها را حذف می‌کند. سند حسابداری در محاسبه بهای همان ماه می‌آید.
/// </summary>
public class StockCountService(IInventoryDbContext db, StockDocService stock, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, Confirmations confirmations, StockLots lots)
{
    /// <summary>سقف ردیف هر سند انبار؛ اختلاف بیشتر در چند سند می‌آید.</summary>
    private const int DocLines = 500;

    public async Task<List<StockCountListItemDto>> ListAsync(string? term, CancellationToken ct, int? latest = null)
    {
        access.Demand(InventoryPermissions.CountView);
        var query = db.StockCounts.AsNoTracking();
        if (access.WarehouseIds() is { } allowed) query = query.Where(c => allowed.Contains(c.WarehouseId));
        if (access.OwnDocsOnly) query = query.Where(c => c.CreatedBy == access.UserId);
        term = PersianText.NormalizeOrNull(term);
        if (term is not null)
        {
            var no = int.TryParse(term, out var n) ? n : 0;
            query = query.Where(c => c.DocNo == no || (c.Description ?? "").Contains(term) || db.Warehouses.Any(w => w.Id == c.WarehouseId && w.Title.Contains(term)));
        }
        var rows = await query.OrderByDescending(c => c.DocDate).ThenByDescending(c => c.DocNo).Take(latest ?? int.MaxValue)
            .Select(c => new
            {
                c.Id, c.DocNo, c.DocDate, Warehouse = db.Warehouses.Where(w => w.Id == c.WarehouseId).Select(w => w.Title).FirstOrDefault(), c.Status, c.Description,
                Lines = c.Lines.Count, Counted = c.Lines.Count(l => l.Count1 != null),
                Differences = c.Lines.Count(l => l.BookQuantity != null && l.BookQuantity != (l.Count3 ?? l.Count1))
            }).ToListAsync(ct);
        return rows.Select(c => new StockCountListItemDto(c.Id, c.DocNo, PersianDate.ToPersian(c.DocDate), c.Warehouse ?? "?", c.Status, c.Lines, c.Counted,
            c.Status == StockCountStatus.Closed ? c.Differences : null, c.Description)).ToList();
    }

    public async Task<StockCountDto> GetAsync(long id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.CountView);
        var count = await LoadAsync(id, false, ct);
        var docs = await DocsAsync(id, ct);
        var amounts = docs.SelectMany(d => d.Lines.Select(l => (Key: (l.ItemId, LotId: l.Lots.Select(k => (int?)k.LotId).FirstOrDefault()), Amount: d.IsReceipt ? l.Amount : -l.Amount))).ToDictionary(x => x.Key, x => x.Amount);
        var ids = count.Lines.Select(l => l.ItemId).ToList();
        var items = await ItemsAsync(ids, ct);
        var book = count.Lines.All(l => l.BookQuantity is not null) ? [] : await BookAsync(count.WarehouseId, count.DocDate, ct);
        var warehouse = await db.Warehouses.Where(w => w.Id == count.WarehouseId).Select(w => w.Title).FirstOrDefaultAsync(ct);
        var info = await LotsAsync(count.Lines.Select(l => l.LotId), ct);
        return new StockCountDto(count.Id, count.DocNo, PersianDate.ToPersian(count.DocDate), count.WarehouseId, warehouse ?? "?", count.Status, count.Description,
            count.ClosedAt is { } at ? PersianDate.ToPersian(DateOnly.FromDateTime(at.ToLocalTime())) : null,
            count.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items[l.ItemId];
                return new StockCountLineDto(l.ItemId, i.Code, i.Title, i.Unit ?? "", i.Group ?? "", l.Count1, l.Count2, l.Count3, l.SurplusPrice, l.Note,
                    l.BookQuantity ?? book.GetValueOrDefault((l.ItemId, l.LotId)), amounts.GetValueOrDefault((l.ItemId, l.LotId)), l.LotId is int lot ? StockLots.Dto(info[lot], 0) : null);
            }).ToList(),
            docs.OrderBy(d => d.DocType).ThenBy(d => d.DocNo).Select(d => new StockCountDocDto(d.Id, d.DocType, d.DocNo)).ToList());
    }

    /// <summary>
    /// کالاهای پیشنهادی شمارش با موجودی سیستم: هر کالایی که در این انبار گردش داشته (یا فقط آن‌ها که موجودی دارند)، در صورت انتخاب فقط یک گروه کالا.
    /// </summary>
    public async Task<List<StockCountLineDto>> CandidatesAsync(int warehouseId, string date, int? groupId, bool withStockOnly, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.CountView);
        access.DemandScope(ScopeKind.Warehouse, warehouseId);
        var book = await BookAsync(warehouseId, PersianDate.Parse(date), ct);
        // سری تمام‌شده در شمارش نمی‌آید مگر اینکه کاربر خودش اضافه کند
        var rows = book.Where(b => b.Value != 0 || !withStockOnly && b.Key.LotId is null).ToList();
        var items = await ItemsAsync(rows.Select(b => b.Key.ItemId).Distinct().ToList(), ct);
        var info = await LotsAsync(rows.Select(b => b.Key.LotId), ct);
        return rows.Select(b => (Item: items[b.Key.ItemId], b.Key.LotId, b.Value)).Where(x => x.Item.CategoryId != ItemCategory.FixedAsset && (groupId is null || x.Item.GroupId == groupId))
            .OrderBy(x => x.Item.Group).ThenBy(x => x.Item.Code).ThenBy(x => x.LotId is int l ? info[l].ExpiryDate : null).ThenBy(x => x.LotId)
            .Select(x => new StockCountLineDto(x.Item.Id, x.Item.Code, x.Item.Title, x.Item.Unit ?? "", x.Item.Group ?? "", null, null, null, null, null, x.Value, null, x.LotId is int lot ? StockLots.Dto(info[lot], 0) : null)).ToList();
    }

    public async Task<long> SaveAsync(long? id, SaveStockCountRequest r, CancellationToken ct)
    {
        access.Demand(id is null ? InventoryPermissions.CountCreate : InventoryPermissions.CountEdit);
        access.DemandScope(ScopeKind.Warehouse, r.WarehouseId);
        await using var tx = await uow.BeginAsync(ct);
        StockCount count;
        if (id is long existing) count = await LoadAsync(existing, true, ct);
        else
        {
            await uow.LockAsync("no:StockCount", ct);
            count = new StockCount((await db.StockCounts.MaxAsync(c => (int?)c.DocNo, ct) ?? 0) + 1, user.UserId, clock.GetUtcNow().UtcDateTime);
        }

        var warehouse = await db.Warehouses.FirstOrDefaultAsync(w => w.Id == r.WarehouseId, ct) ?? throw new DomainException("انبار انتخاب نشده یا پیدا نشد.");
        if (!warehouse.IsActive && warehouse.Id != count.WarehouseId) throw new DomainException($"انبار «{warehouse.Title}» غیرفعال است.");
        var date = PersianDate.Parse(r.Date);
        if (!await db.FiscalYears.AnyAsync(y => y.StartDate <= date && y.EndDate >= date, ct))
            throw new DomainException($"تاریخ {PersianDate.ToPersian(date)} در هیچ سال مالی تعریف‌شده‌ای نیست.");
        var ids = r.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Title, i.Kind, i.CategoryId }).ToDictionaryAsync(i => i.Id, ct);
        if (r.Lines.FirstOrDefault(l => !items.ContainsKey(l.ItemId)) is not null) throw new DomainException("کالای یکی از ردیف‌ها انتخاب نشده یا پیدا نشد.");
        if (items.Values.FirstOrDefault(i => i.Kind != ItemKind.Goods) is { } service) throw new DomainException($"«{service.Title}» خدمت است و در انبار شمرده نمی‌شود.");

        if (items.Values.FirstOrDefault(i => i.CategoryId == ItemCategory.FixedAsset) is { } asset) throw new DomainException($"«{asset.Title}» دارایی ثابت است و در انبارگردانی نمی‌آید؛ خروجش را از کارت اموال ثبت کنید.");

        count.SetHeader(date, warehouse.Id, r.Description);
        var before = count.Lines.Select(l => l.LotId).OfType<int>().ToList();
        // شماره سری ردیف‌ها با همان قاعده رسید: سری تازه ساخته می‌شود
        var resolved = await lots.ResolveAsync(StockDocType.CountSurplus, date, warehouse.Id, 0, r.Lines.Select(l => new StockLineRequest(l.ItemId, 1, Lots: l.Lot is null ? null : [l.Lot with { Quantity = 1 }])).ToList(), ct);
        count.SetLines(r.Lines.Select((l, i) => new StockCountInput(l.ItemId, l.Count1, l.Count2, l.Count3, l.SurplusPrice, l.Note, resolved[i]?[0].LotId)).ToList());
        if (id is null) db.Add(count); else count.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await lots.CleanupAsync(before, ct);
        await tx.CommitAsync(ct);
        return count.Id;
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.CountDelete);
        await using var tx = await uow.BeginAsync(ct);
        var count = await LoadAsync(id, true, ct);
        count.EnsureCounting("حذف");
        var before = count.Lines.Select(l => l.LotId).OfType<int>().ToList();
        db.Remove(count);
        await db.SaveChangesAsync(ct);
        await lots.CleanupAsync(before, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>ثبت اختلاف: رسید اضافی و حواله کسری در تاریخ شمارش، با موجودی سیستم همین لحظه.</summary>
    public async Task<StockCountResultDto> CloseAsync(long id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.CountClose);
        await using var tx = await uow.BeginAsync(ct);
        var count = await LoadAsync(id, true, ct);
        count.EnsureRecounted(); // پیش از پرسیدن از کاربر
        var pending = count.Lines.Count(l => l.Final is null && !l.NeedsRecount);
        if (pending > 0 && pending < count.Lines.Count)
            confirmations.Demand("count-pending", $"{pending:#,0} کالا شمرده نشده است. برای آن‌ها اختلافی ثبت نمی‌شود و موجودی سیستم همان می‌ماند. انبارگردانی بسته شود؟");
        var book = await BookAsync(count.WarehouseId, count.DocDate, ct);
        count.Close(book, user.UserId, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);

        var differences = count.Lines.OrderBy(l => l.RowNo).Where(l => l.Final is not null && l.Final != l.BookQuantity).ToList();
        var surplus = differences.Where(l => l.Final > l.BookQuantity).Select(l => new StockLineRequest(l.ItemId, l.Final!.Value - l.BookQuantity!.Value, EnteredPrice: l.SurplusPrice, Description: l.Note, Lots: Lot(l))).ToList();
        var shortage = differences.Where(l => l.Final < l.BookQuantity).Select(l => new StockLineRequest(l.ItemId, l.BookQuantity!.Value - l.Final!.Value, Description: l.Note, Lots: Lot(l))).ToList();
        foreach (var (type, lines) in new[] { (StockDocType.CountSurplus, surplus), (StockDocType.CountShortage, shortage) })
            foreach (var part in lines.Chunk(DocLines))
                await stock.CreateCoreAsync(new SaveStockDocRequest(type, PersianDate.ToPersian(count.DocDate), count.WarehouseId, null, $"انبارگردانی {count.DocNo:000000}", [.. part]),
                    (StockCount.Module, count.Id), ct);
        await tx.CommitAsync(ct);
        return new StockCountResultDto(surplus.Count, shortage.Count);
    }

    /// <summary>برگشت از بستن: سندهای اختلاف حذف می‌شوند و شمارش دوباره قابل اصلاح است.</summary>
    public async Task ReopenAsync(long id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.CountClose);
        await using var tx = await uow.BeginAsync(ct);
        var count = await LoadAsync(id, true, ct);
        if (count.Status != StockCountStatus.Closed) throw new DomainException("این انبارگردانی باز است.");
        // اول کسری‌ها (موجودی را بالا می‌برد)، بعد اضافی‌ها
        foreach (var doc in (await DocsAsync(id, ct)).OrderByDescending(d => d.DocType)) await stock.DeleteCoreAsync(doc.Id, true, ct);
        count.Reopen();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static List<LotInput>? Lot(StockCountLine l) => l.LotId is int id ? [new LotInput(LotId: id)] : null;

    private async Task<Dictionary<int, Lot>> LotsAsync(IEnumerable<int?> ids, CancellationToken ct)
    {
        var list = ids.OfType<int>().Distinct().ToList();
        return list.Count == 0 ? [] : await db.Lots.AsNoTracking().Where(l => list.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
    }

    private Task<List<StockDoc>> DocsAsync(long id, CancellationToken ct) =>
        db.StockDocs.AsNoTracking().Include(d => d.Lines).ThenInclude(l => l.Lots).Where(d => d.SourceModule == StockCount.Module && d.SourceId == id).ToListAsync(ct);

    /// <summary>موجودی سیستم هر کالای دارای گردش تا پایان روز؛ کالای سری‌دار به تفکیک سری.</summary>
    private async Task<Dictionary<(int ItemId, int? LotId), decimal>> BookAsync(int warehouseId, DateOnly date, CancellationToken ct)
    {
        var book = await db.StockDocs.AsNoTracking().Where(d => d.WarehouseId == warehouseId && d.DocDate <= date)
            .SelectMany(d => d.Lines.Where(l => !l.Lots.Any()).Select(l => new { l.ItemId, Qty = (byte)d.DocType < 10 ? l.Quantity : -l.Quantity }))
            .GroupBy(x => x.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Qty) }).ToDictionaryAsync(x => (x.Key, (int?)null), x => x.Qty, ct);
        foreach (var m in await db.LotMoves.Where(m => m.WarehouseId == warehouseId && m.DocDate <= date).GroupBy(m => new { m.ItemId, m.LotId }).Select(g => new { g.Key.ItemId, g.Key.LotId, Qty = g.Sum(m => m.Quantity) }).ToListAsync(ct))
            book[(m.ItemId, m.LotId)] = m.Qty;
        return book;
    }

    private sealed record ItemInfo(int Id, string Code, string Title, int GroupId, string? Group, string? Unit, byte? CategoryId);

    private async Task<Dictionary<int, ItemInfo>> ItemsAsync(List<int> ids, CancellationToken ct) =>
        await db.Items.Where(i => ids.Contains(i.Id))
            .Select(i => new ItemInfo(i.Id, i.Code, i.Title, i.GroupId, db.ItemGroups.Where(g => g.Id == i.GroupId).Select(g => g.Title).FirstOrDefault(),
                db.Units.Where(u => u.Id == i.UnitId).Select(u => u.Title).FirstOrDefault(), i.CategoryId))
            .ToDictionaryAsync(i => i.Id, ct);

    private async Task<StockCount> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.StockCounts.Include(c => c.Lines).AsQueryable();
        var count = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException($"انبارگردانی با شناسه {id} پیدا نشد.");
        access.DemandScope(ScopeKind.Warehouse, count.WarehouseId);
        access.DemandOwner(count.CreatedBy);
        return count;
    }
}
