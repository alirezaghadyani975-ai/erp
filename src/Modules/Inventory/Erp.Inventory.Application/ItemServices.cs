using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>گروه‌های کالا با معین‌های فروش، برگشت و خرید.</summary>
public class ItemGroupService(IInventoryDbContext db, IAccessControl access)
{
    /// <summary>فهرست گروه‌ها (آزاد؛ فرم‌های کالا، خرید و فروش لازمش دارند).</summary>
    public async Task<List<ItemGroupDto>> GetAllAsync(bool includeInactive, CancellationToken ct)
    {
        var groups = await db.ItemGroups.AsNoTracking().Where(g => includeInactive || g.IsActive).OrderBy(g => g.Title).ToListAsync(ct);
        var counts = await db.Items.GroupBy(i => i.GroupId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var ids = groups.SelectMany(g => new[] { g.SalesAccountId, g.SalesReturnAccountId, g.PurchaseAccountId ?? 0, g.CostAccountId ?? 0 }).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Code} - {a.Title}", ct);
        return groups.Select(g => new ItemGroupDto(g.Id, g.ParentId, g.Title, g.Kind,
            g.SalesAccountId, accounts.GetValueOrDefault(g.SalesAccountId, "?"),
            g.SalesReturnAccountId, accounts.GetValueOrDefault(g.SalesReturnAccountId, "?"),
            g.PurchaseAccountId, g.PurchaseAccountId is int p ? accounts.GetValueOrDefault(p, "?") : null,
            g.IsActive, counts.GetValueOrDefault(g.Id),
            g.CostAccountId, g.CostAccountId is int c ? accounts.GetValueOrDefault(c, "?") : null)).ToList();
    }

    public async Task<int> CreateAsync(SaveItemGroupRequest request, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.Groups);
        await ValidateAccountsAsync(request, ct);
        var group = new ItemGroup(request.Title, request.Kind, request.SalesAccountId, request.SalesReturnAccountId,
            request.PurchaseAccountId, request.ParentId, await CostAccountAsync(request, null, ct));
        if (!request.IsActive) group.Deactivate();
        await EnsureUniqueAsync(group, ct);
        db.Add(group);
        await db.SaveChangesAsync(ct);
        return group.Id;
    }

    /// <summary>اصلاح گروه. نوع گروهی که کالا دارد عوض نمی‌شود؛ تغییر معین‌ها روی فاکتورهای بعدی (و اصلاح فاکتورهای قبلی) اثر دارد.</summary>
    public async Task UpdateAsync(int id, SaveItemGroupRequest request, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.Groups);
        var group = await db.ItemGroups.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("گروه کالا پیدا نشد.");
        if (group.Kind != request.Kind && await db.Items.AnyAsync(i => i.GroupId == id, ct))
            throw new DomainException($"گروه «{group.Title}» کالا دارد؛ نوعش (کالا/خدمت) عوض نمی‌شود.");
        if (request.ParentId is int parent && await IsDescendantAsync(parent, id, ct))
            throw new DomainException("گروه نمی‌تواند زیرمجموعه زیرگروه خودش باشد.");
        await ValidateAccountsAsync(request, ct);

        group.Update(request.Title, request.Kind, request.SalesAccountId, request.SalesReturnAccountId, request.PurchaseAccountId, request.ParentId,
            await CostAccountAsync(request, group, ct));
        if (request.IsActive) group.Activate(); else group.Deactivate();
        await EnsureUniqueAsync(group, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.Groups);
        var group = await db.ItemGroups.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("گروه کالا پیدا نشد.");
        if (await db.Items.AnyAsync(i => i.GroupId == id, ct))
            throw new DomainException($"گروه «{group.Title}» کالا دارد و حذف نمی‌شود؛ می‌توانید غیرفعالش کنید.");
        if (await db.ItemGroups.AnyAsync(g => g.ParentId == id, ct))
            throw new DomainException($"گروه «{group.Title}» زیرگروه دارد و حذف نمی‌شود.");
        db.Remove(group);
        await db.SaveChangesAsync(ct);
    }

    private async Task ValidateAccountsAsync(SaveItemGroupRequest r, CancellationToken ct)
    {
        var ids = new[] { r.SalesAccountId, r.SalesReturnAccountId, r.PurchaseAccountId ?? 0, r.CostAccountId ?? 0 }.Where(i => i > 0).Distinct().ToList();
        var found = await db.Accounts.Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        foreach (var missing in ids.Where(i => found.All(a => a.Id != i)))
            throw new DomainException("معین انتخاب‌شده پیدا نشد یا معین (سطح ۳) نیست.");
        if (found.FirstOrDefault(a => !a.IsActive) is { } inactive)
            throw new DomainException($"معین «{inactive.Code} - {inactive.Title}» غیرفعال است.");
    }

    /// <summary>معین بهای تمام‌شده گروه کالا: از درخواست، یا همان قبلی، یا پیش‌فرض 7001.</summary>
    private async Task<int?> CostAccountAsync(SaveItemGroupRequest r, ItemGroup? current, CancellationToken ct) =>
        r.Kind != ItemKind.Goods ? null
        : r.CostAccountId ?? current?.CostAccountId
          ?? await db.Accounts.Where(a => a.Code == "7001").Select(a => (int?)a.Id).FirstOrDefaultAsync(ct);

    private async Task<bool> IsDescendantAsync(int candidate, int ancestor, CancellationToken ct)
    {
        var parents = await db.ItemGroups.Select(g => new { g.Id, g.ParentId }).ToDictionaryAsync(g => g.Id, g => g.ParentId, ct);
        for (int? cur = candidate; cur is int c; cur = parents.GetValueOrDefault(c))
            if (c == ancestor) return true;
        return false;
    }

    private async Task EnsureUniqueAsync(ItemGroup group, CancellationToken ct)
    {
        if (await db.ItemGroups.AnyAsync(g => g.Id != group.Id && g.Title == group.Title, ct))
            throw new DomainException($"گروه کالای «{group.Title}» قبلاً تعریف شده است.");
    }
}

/// <summary>کالا و خدمات.</summary>
public class ItemService(IInventoryDbContext db, IAccessControl access, TimeProvider clock, IUnitOfWork uow, ICurrentUser user, Confirmations confirmations)
{
    /// <summary>حداکثر کالا در فهرست بدون جستجو؛ صفحه باید بگوید که فهرست کامل نیست.</summary>
    public const int MaxListed = 5000;

    /// <summary>جستجو (آزاد؛ فرم‌های خرید و فروش لازمش دارند): کد، عنوان، بارکد یا شناسه مودیان.</summary>
    public async Task<List<ItemDto>> SearchAsync(string? term, int? groupId, ItemKind? kind, bool includeInactive, CancellationToken ct)
    {
        var query = db.Items.AsNoTracking();
        if (!includeInactive) query = query.Where(i => i.IsActive);
        if (groupId is int g) query = query.Where(i => i.GroupId == g);
        if (kind is { } k) query = query.Where(i => i.Kind == k);
        term = PersianText.NormalizeOrNull(term);
        if (term is not null)
            query = query.Where(i => i.Title.Contains(term) || i.Code.StartsWith(term) || i.Barcode == term || i.TaxItemId == term);
        var items = await query.OrderBy(i => i.Code).Take(term is null ? MaxListed : 100).ToListAsync(ct);
        return await ToDtosAsync(items, ct);
    }

    public async Task<ItemDto> GetAsync(int id, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("کالا پیدا نشد.");
        return (await ToDtosAsync([item], ct))[0];
    }

    public async Task<List<ItemUnitDto>> GetUnitsAsync(CancellationToken ct) =>
        await db.Units.Where(u => u.IsActive).OrderBy(u => u.Title).Select(u => new ItemUnitDto(u.Id, u.Title)).ToListAsync(ct);

    /// <summary>کد پیشنهادی بعدی: بزرگترین کد عددی + ۱ (حداقل ۶ رقم).</summary>
    public async Task<string> NextCodeAsync(CancellationToken ct)
    {
        var codes = await db.Items.Select(i => i.Code).ToListAsync(ct);
        var max = codes.Select(c => long.TryParse(c, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        return (max + 1).ToString("000000");
    }

    public async Task<int> CreateAsync(SaveItemRequest request, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemCreate);
        var group = await GroupAsync(request.GroupId, null, ct);
        await EnsureUnitAsync(request.UnitId, null, ct);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("code:Item", ct);
        var code = string.IsNullOrWhiteSpace(request.Code) ? await NextCodeAsync(ct) : request.Code;
        if (group.Kind == ItemKind.Goods) await EnsureCategoryAsync(request.CategoryId, null, ct);
        var item = new Item(code, request.Title, group, request.UnitId, request.TaxItemId, request.VatExempt, request.Barcode,
            request.SalesPrice, request.Notes, clock.GetUtcNow().UtcDateTime, request.CategoryId, request.MinStock, request.AssetTypeId);
        await EnsureAssetTypeAsync(item, null, ct);
        if (!request.IsActive) item.Deactivate();
        await SetPacksAsync(item, request.Packs, ct);
        if (request.Lots is { } lots) item.SetLots(lots.Tracking, lots.ShelfLifeDays, lots.ExpiryAlertDays, lots.Quarantine);
        if (request.Planning is { } plan) item.SetPlanning(plan.LeadTimeDays, plan.MinOrderQuantity, plan.OrderMultiple);
        await EnsureUniqueAsync(item, ct);
        db.Add(item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return item.Id;
    }

    /// <summary>
    /// ورود گروهی کالا (از اکسل): همه سطرها با همان قواعد فرم بررسی می‌شوند و با <paramref name="commit"/> فقط اگر هیچ سطری خطا ندارد
    /// با هم ثبت می‌شوند. خروجی: خطای هر سطر به ترتیب (null = بی‌خطا).
    /// </summary>
    public async Task<List<string?>> ImportAsync(List<SaveItemRequest> rows, bool commit, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemCreate);
        var groups = await db.ItemGroups.Where(g => g.IsActive).ToDictionaryAsync(g => g.Id, ct);
        var units = (await db.Units.Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct)).ToHashSet();
        var categories = (await db.ItemCategories.Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("code:Item", ct);
        var existing = await db.Items.Select(i => new { i.Code, i.Barcode, i.Title }).ToListAsync(ct);
        var codes = existing.Select(i => i.Code).ToHashSet();
        var barcodes = existing.Select(i => i.Barcode).OfType<string>().ToHashSet();
        var titles = existing.Select(i => i.Title).ToHashSet();
        // کدهای خودکار بعد از بزرگ‌ترین کد دیتابیس و خود فایل
        var next = codes.Concat(rows.Select(r => PersianText.NormalizeOrNull(r.Code) ?? "")).Select(c => long.TryParse(c, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        var now = clock.GetUtcNow().UtcDateTime;
        var errors = new List<string?>(rows.Count);
        foreach (var r in rows)
        {
            try
            {
                var group = groups.GetValueOrDefault(r.GroupId) ?? throw new DomainException("گروه کالا پیدا نشد یا غیرفعال است.");
                if (!units.Contains(r.UnitId)) throw new DomainException("واحد سنجش پیدا نشد یا غیرفعال است.");
                if (group.Kind == ItemKind.Goods && (r.CategoryId is not byte cid || !categories.Contains(cid)))
                    throw new DomainException("نوع کالا (مواد، نیم‌ساخته، محصول، ...) الزامی است.");
                var item = new Item(string.IsNullOrWhiteSpace(r.Code) ? (++next).ToString("000000") : r.Code, r.Title, group, r.UnitId, r.TaxItemId, r.VatExempt,
                    r.Barcode, r.SalesPrice, r.Notes, now, r.CategoryId, r.MinStock, r.AssetTypeId);
                if (r.Lots is { } lots) item.SetLots(lots.Tracking, lots.ShelfLifeDays, lots.ExpiryAlertDays, lots.Quarantine);
                if (r.Planning is { } plan) item.SetPlanning(plan.LeadTimeDays, plan.MinOrderQuantity, plan.OrderMultiple);
                if (!codes.Add(item.Code)) throw new DomainException($"کد کالای «{item.Code}» تکراری است (در برنامه یا همین فایل).");
                if (item.Barcode is { } b && !barcodes.Add(b)) throw new DomainException($"بارکد «{b}» تکراری است (در برنامه یا همین فایل).");
                if (!titles.Add(item.Title)) throw new DomainException($"کالایی با عنوان «{item.Title}» هست (در برنامه یا همین فایل).");
                db.Add(item);
                errors.Add(null);
            }
            catch (DomainException ex) { errors.Add(ex.Message); }
        }
        if (!commit || errors.Any(e => e is not null)) return errors;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return errors;
    }

    /// <summary>اصلاح کالا. کالایی که در فاکتور آمده نوعش (با تغییر گروه به گروه خدمات یا برعکس) عوض نمی‌شود.</summary>
    public async Task UpdateAsync(int id, SaveItemRequest request, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemEdit);
        await using var tx = await uow.BeginAsync(ct);
        var item = await db.Items.Include(i => i.Packs).FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("کالا پیدا نشد.");
        var group = await GroupAsync(request.GroupId, item.GroupId, ct);
        if (group.Kind != item.Kind && await db.IsItemUsedAsync(id, ct))
            throw new DomainException($"«{item.Title}» در فاکتور آمده است؛ از کالا به خدمت یا برعکس تغییر نمی‌کند.");
        await EnsureUnitAsync(request.UnitId, item.UnitId, ct);
        if (group.Kind == ItemKind.Goods && request.CategoryId != item.CategoryId)
        {
            await EnsureCategoryAsync(request.CategoryId, item.CategoryId, ct);
            if (item.CategoryId is not null && await db.StockDocs.AnyAsync(d => d.Lines.Any(l => l.ItemId == id), ct))
                throw new DomainException($"«{item.Title}» سند انبار دارد؛ نوعش (و معین موجودی‌اش) عوض نمی‌شود.");
        }

        var previousType = item.AssetTypeId;
        item.Update(string.IsNullOrWhiteSpace(request.Code) ? item.Code : request.Code, request.Title, group, request.UnitId,
            request.TaxItemId, request.VatExempt, request.Barcode, request.SalesPrice, request.Notes, request.CategoryId, request.MinStock, request.AssetTypeId);
        if (item.AssetTypeId != previousType)
        {
            await EnsureAssetTypeAsync(item, previousType, ct);
            if (previousType is not null && await db.StockDocs.AnyAsync(d => d.Lines.Any(l => l.ItemId == id), ct)) throw new DomainException($"«{item.Title}» سند انبار دارد؛ نوع دارایی‌اش عوض نمی‌شود.");
        }
        await SetPacksAsync(item, request.Packs, ct);
        if (request.IsActive) item.Activate(); else item.Deactivate();
        await EnsureUniqueAsync(item, ct);
        await SetLotsAsync(item, request.Lots, ct);
        if (request.Planning is { } plan) item.SetPlanning(plan.LeadTimeDays, plan.MinOrderQuantity, plan.OrderMultiple);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// روشن کردن رهگیری برای کالایی که گردش دارد، همه گردش قبلی را در یک سری «پیش از رهگیری» می‌گذارد تا مانده هر سری از اول درست باشد؛
    /// خاموش کردن فقط تا وقتی ممکن است که سری دیگری ثبت نشده باشد.
    /// </summary>
    private async Task SetLotsAsync(Item item, ItemLotRequest? request, CancellationToken ct)
    {
        var before = item.LotTracking;
        // نوع کالا ممکن است عوض شده باشد؛ قاعده‌ها حتی بدون تغییر رهگیری دوباره سنجیده شوند
        item.SetLots(request?.Tracking ?? before, request is null ? item.ShelfLifeDays : request.ShelfLifeDays, request is null ? item.ExpiryAlertDays : request.ExpiryAlertDays, request?.Quarantine ?? item.LotQuarantine);
        if (before == item.LotTracking) return;
        if (before == LotTracking.None)
        {
            var used = await db.StockDocs.AnyAsync(d => d.Lines.Any(l => l.ItemId == item.Id), ct) || await db.StockCounts.AnyAsync(c => c.Lines.Any(l => l.ItemId == item.Id), ct);
            if (!used) return;
            confirmations.Demand("lots-on", $"«{item.Title}» گردش انبار دارد. موجودی فعلی‌اش در یک سری به نام «{Lot.LegacyNo}» می‌رود و از این پس هر رسیدش شماره سری می‌خواهد. رهگیری روشن شود؟");
            var legacy = Lot.Legacy(item.Id, user.UserId, clock.GetUtcNow().UtcDateTime);
            db.Add(legacy);
            await db.SaveChangesAsync(ct);
            await db.AttachLegacyLotAsync(item.Id, legacy.Id, ct);
        }
        else if (item.LotTracking == LotTracking.None)
        {
            var lots = await db.Lots.Where(l => l.ItemId == item.Id).ToListAsync(ct);
            if (lots.Any(l => !l.IsLegacy)) throw new DomainException($"«{item.Title}» سری ساخت ثبت‌شده دارد؛ رهگیری‌اش خاموش نمی‌شود.");
            foreach (var legacy in lots) { await db.DetachLegacyLotAsync(legacy.Id, ct); db.Remove(legacy); }
        }
    }

    /// <summary>حذف کالایی که در هیچ فاکتوری نیامده؛ در غیر این صورت فقط غیرفعال می‌شود.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemDelete);
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("کالا پیدا نشد.");
        if (await db.IsItemUsedAsync(id, ct))
            throw new DomainException($"«{item.Title}» در فاکتور آمده است و حذف نمی‌شود؛ می‌توانید غیرفعالش کنید.");
        db.Remove(item);
        await db.SaveChangesAsync(ct);
    }

    private async Task<ItemGroup> GroupAsync(int groupId, int? currentGroupId, CancellationToken ct)
    {
        var group = await db.ItemGroups.FirstOrDefaultAsync(g => g.Id == groupId, ct)
                    ?? throw new DomainException("گروه کالا انتخاب نشده یا پیدا نشد.");
        if (!group.IsActive && group.Id != currentGroupId) throw new DomainException($"گروه «{group.Title}» غیرفعال است.");
        return group;
    }

    private async Task EnsureCategoryAsync(byte? categoryId, byte? current, CancellationToken ct)
    {
        if (categoryId is null) throw new DomainException("نوع کالا (مواد، نیم‌ساخته، محصول، ...) الزامی است.");
        if (!await db.ItemCategories.AnyAsync(c => c.Id == categoryId, ct)) throw new DomainException("نوع کالا پیدا نشد.");
    }

    private async Task EnsureAssetTypeAsync(Item item, int? current, CancellationToken ct)
    {
        if (item.AssetTypeId is int type && await db.AssetTypes.FirstOrDefaultAsync(t => t.Id == type, ct) is var found && (found is null || !found.IsActive && type != current))
            throw new DomainException("نوع دارایی پیدا نشد یا غیرفعال است.");
    }

    private async Task EnsureUnitAsync(short unitId, short? current, CancellationToken ct)
    {
        var unit = await db.Units.FirstOrDefaultAsync(u => u.Id == unitId, ct) ?? throw new DomainException("واحد سنجش انتخاب نشده یا پیدا نشد.");
        if (!unit.IsActive && unit.Id != current) throw new DomainException($"واحد «{unit.Title}» غیرفعال است.");
    }

    /// <param name="packs">null = دست نزن (ورود از اکسل و فرم‌های قدیمی).</param>
    private async Task SetPacksAsync(Item item, List<ItemPackRequest>? packs, CancellationToken ct)
    {
        if (packs is null) return;
        if (packs.Count > 0 && item.Kind == ItemKind.Service) throw new DomainException("خدمت واحد فرعی ندارد.");
        var ids = packs.Select(p => p.UnitId).Distinct().ToList();
        if (await db.Units.CountAsync(u => ids.Contains(u.Id), ct) != ids.Count) throw new DomainException("واحد فرعی پیدا نشد.");
        item.SetPacks(packs.Select(p => (p.UnitId, p.Factor)).ToList());
    }

    private async Task EnsureUniqueAsync(Item item, CancellationToken ct)
    {
        if (await db.Items.AnyAsync(i => i.Id != item.Id && i.Code == item.Code, ct))
            throw new DomainException($"کد کالای «{item.Code}» قبلاً استفاده شده است.");
        if (item.Barcode is { } b && await db.Items.AnyAsync(i => i.Id != item.Id && i.Barcode == b, ct))
            throw new DomainException($"بارکد «{b}» برای کالای دیگری ثبت شده است.");
    }

    private async Task<List<ItemDto>> ToDtosAsync(List<Item> items, CancellationToken ct)
    {
        var groups = await db.ItemGroups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Title, ct);
        var units = await db.Units.ToDictionaryAsync(u => u.Id, u => u.Title, ct);
        var categories = await db.ItemCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var ids = items.Select(i => i.Id).ToList();
        var packs = (await (ids.Count > 100 ? db.Items : db.Items.Where(i => ids.Contains(i.Id))).AsNoTracking().SelectMany(i => i.Packs).ToListAsync(ct)).ToLookup(p => p.ItemId);
        var types = items.Any(i => i.AssetTypeId is not null) ? await db.AssetTypes.ToDictionaryAsync(t => t.Id, t => t.Title, ct) : [];
        return items.Select(i => new ItemDto(i.Id, i.Code, i.Title, i.Kind, i.GroupId, groups.GetValueOrDefault(i.GroupId, "?"),
            i.UnitId, units.GetValueOrDefault(i.UnitId, "?"), i.TaxItemId, i.VatExempt, i.Barcode, i.SalesPrice, i.IsActive, i.Notes, i.CategoryId,
            i.CategoryId is byte c ? categories.GetValueOrDefault(c) : null, i.MinStock, i.AssetTypeId, i.AssetTypeId is int t ? types.GetValueOrDefault(t) : null)
        {
            LotTracking = i.LotTracking, ShelfLifeDays = i.ShelfLifeDays, ExpiryAlertDays = i.ExpiryAlertDays, LotQuarantine = i.LotQuarantine, LeadTimeDays = i.LeadTimeDays, MinOrderQuantity = i.MinOrderQuantity, OrderMultiple = i.OrderMultiple,
            Packs = packs[i.Id].OrderBy(p => p.Factor).Select(p => new ItemPackDto(p.UnitId, units.GetValueOrDefault(p.UnitId, "?"), p.Factor)).ToList()
        }).ToList();
    }
}

/// <summary>
/// انواع کالا (هفت نوع ثابت): معین موجودی و قاعده‌های مجاز خرید، فروش، مصرف و تولید. فهرست آزاد است؛ اصلاح با مجوز گروه‌های کالا.
/// </summary>
public class ItemCategoryService(IInventoryDbContext db, IAccessControl access)
{
    public async Task<List<ItemCategoryDto>> GetAllAsync(CancellationToken ct)
    {
        var categories = await db.ItemCategories.AsNoTracking().OrderBy(c => c.SortOrder).ToListAsync(ct);
        var ids = categories.Select(c => c.InventoryAccountId ?? 0).ToList();
        var accounts = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Code} - {a.Title}", ct);
        var counts = await db.Items.Where(i => i.CategoryId != null).GroupBy(i => i.CategoryId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return categories.Select(c => new ItemCategoryDto(c.Id, c.Title, c.InventoryAccountId,
            c.InventoryAccountId is int a ? accounts.GetValueOrDefault(a) : null, c.CanPurchase, c.CanSell, c.CanConsume, c.CanProductionInput,
            c.CanProductionOutput, c.IsScrap, counts.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task UpdateAsync(byte id, SaveItemCategoryRequest r, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.Groups);
        var c = await db.ItemCategories.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("نوع کالا پیدا نشد.");
        if (r.InventoryAccountId is int acc && !await db.Accounts.AnyAsync(a => a.Id == acc && a.IsActive, ct))
            throw new DomainException("معین موجودی پیدا نشد یا غیرفعال است.");
        if (r.InventoryAccountId != c.InventoryAccountId && await db.StockDocs.AnyAsync(d => d.Lines.Any(l => db.Items.Any(i => i.Id == l.ItemId && i.CategoryId == id)), ct))
            throw new DomainException($"کالاهای نوع «{c.Title}» سند انبار دارند؛ معین موجودی این نوع عوض نمی‌شود.");
        c.Update(r.InventoryAccountId, r.CanPurchase, r.CanSell, r.CanConsume, r.CanProductionInput, r.CanProductionOutput);
        await db.SaveChangesAsync(ct);
    }
}
