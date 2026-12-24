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
    string? Note, decimal Book, decimal? Amount);

public sealed record StockCountDocDto(long Id, StockDocType Type, int DocNo);

public sealed record StockCountDto(long Id, int DocNo, string Date, int WarehouseId, string Warehouse, StockCountStatus Status, string? Description, string? ClosedAt,
    List<StockCountLineDto> Lines, List<StockCountDocDto> Docs);

public sealed record StockCountLineRequest(int ItemId, decimal? Count1, decimal? Count2 = null, decimal? Count3 = null, decimal? SurplusPrice = null, string? Note = null);

public sealed record SaveStockCountRequest(string Date, int WarehouseId, string? Description, List<StockCountLineRequest> Lines);

public sealed record StockCountResultDto(int Surplus, int Shortage);

/// <summary>
/// انبارگردانی: شمارش یک انبار در پایان یک روز. تا «بستن» هیچ اثری روی موجودی ندارد؛ بستن اختلاف را با رسید اضافی و حواله کسری
/// همان تاریخ می‌زند و «باز کردن دوباره» همان سندها را حذف می‌کند. سند حسابداری در محاسبه بهای همان ماه می‌آید.
/// </summary>
public class StockCountService(IInventoryDbContext db, StockDocService stock, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, Confirmations confirmations)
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
        var amounts = docs.SelectMany(d => d.Lines.Select(l => (l.ItemId, Amount: d.IsReceipt ? l.Amount : -l.Amount))).ToDictionary(x => x.ItemId, x => x.Amount);
        var ids = count.Lines.Select(l => l.ItemId).ToList();
        var items = await ItemsAsync(ids, ct);
        var book = count.Lines.All(l => l.BookQuantity is not null) ? [] : await BookAsync(count.WarehouseId, count.DocDate, ct);
        var warehouse = await db.Warehouses.Where(w => w.Id == count.WarehouseId).Select(w => w.Title).FirstOrDefaultAsync(ct);
        return new StockCountDto(count.Id, count.DocNo, PersianDate.ToPersian(count.DocDate), count.WarehouseId, warehouse ?? "?", count.Status, count.Description,
            count.ClosedAt is { } at ? PersianDate.ToPersian(DateOnly.FromDateTime(at.ToLocalTime())) : null,
            count.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items[l.ItemId];
                return new StockCountLineDto(l.ItemId, i.Code, i.Title, i.Unit ?? "", i.Group ?? "", l.Count1, l.Count2, l.Count3, l.SurplusPrice, l.Note,
                    l.BookQuantity ?? book.GetValueOrDefault(l.ItemId), amounts.GetValueOrDefault(l.ItemId));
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
        var ids = book.Where(b => !withStockOnly || b.Value != 0).Select(b => b.Key).ToList();
        var items = await ItemsAsync(ids, ct);
        return items.Values.Where(i => i.CategoryId != ItemCategory.FixedAsset && (groupId is null || i.GroupId == groupId))
            .OrderBy(i => i.Group).ThenBy(i => i.Code)
            .Select(i => new StockCountLineDto(i.Id, i.Code, i.Title, i.Unit ?? "", i.Group ?? "", null, null, null, null, null, book[i.Id], null)).ToList();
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
        count.SetLines(r.Lines.Select(l => new StockCountInput(l.ItemId, l.Count1, l.Count2, l.Count3, l.SurplusPrice, l.Note)).ToList());
        if (id is null) db.Add(count); else count.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return count.Id;
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.CountDelete);
        await using var tx = await uow.BeginAsync(ct);
        var count = await LoadAsync(id, true, ct);
        count.EnsureCounting("حذف");
        db.Remove(count);
        await db.SaveChangesAsync(ct);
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
        var surplus = differences.Where(l => l.Final > l.BookQuantity).Select(l => new StockLineRequest(l.ItemId, l.Final!.Value - l.BookQuantity!.Value, EnteredPrice: l.SurplusPrice, Description: l.Note)).ToList();
        var shortage = differences.Where(l => l.Final < l.BookQuantity).Select(l => new StockLineRequest(l.ItemId, l.BookQuantity!.Value - l.Final!.Value, Description: l.Note)).ToList();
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

    private Task<List<StockDoc>> DocsAsync(long id, CancellationToken ct) =>
        db.StockDocs.AsNoTracking().Include(d => d.Lines).Where(d => d.SourceModule == StockCount.Module && d.SourceId == id).ToListAsync(ct);

    /// <summary>موجودی سیستم هر کالای دارای گردش تا پایان روز.</summary>
    private Task<Dictionary<int, decimal>> BookAsync(int warehouseId, DateOnly date, CancellationToken ct) =>
        db.StockDocs.AsNoTracking().Where(d => d.WarehouseId == warehouseId && d.DocDate <= date)
            .SelectMany(d => d.Lines.Select(l => new { l.ItemId, Qty = (byte)d.DocType < 10 ? l.Quantity : -l.Quantity }))
            .GroupBy(x => x.ItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Qty) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);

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
