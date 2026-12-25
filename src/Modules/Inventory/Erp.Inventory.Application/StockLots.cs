using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>
/// سری ساخت در سندهای انبار: ساختن سری تازه هنگام ورود، برداشتن از سری‌ها هنگام خروج (خودکار: نزدیک‌ترین انقضا)، سری‌های برگشتی از ردیف مبدأ
/// و کنترل منفی نشدن هر سری در هر انبار و تاریخ. مجوز ندارد؛ فقط StockDocService صدایش می‌زند.
/// </summary>
public class StockLots(IInventoryDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, Confirmations confirmations)
{
    private sealed record Tracked(int Id, string Title, LotTracking Tracking, int? ShelfLife, bool Quarantine);

    /// <summary>سری‌های هر ردیف به ترتیب؛ ردیف کالای بی‌رهگیری null است. سری‌های تازه همین‌جا ذخیره می‌شوند (داخل تراکنش سند).</summary>
    internal async Task<List<IReadOnlyList<LotQuantity>?>> ResolveAsync(StockDocType type, DateOnly date, int warehouseId, long docId, List<StockLineRequest> lines, CancellationToken ct)
    {
        var ids = lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id) && i.LotTracking != LotTracking.None)
            .Select(i => new Tracked(i.Id, i.Title, i.LotTracking, i.ShelfLifeDays, i.LotQuarantine)).ToDictionaryAsync(i => i.Id, ct);
        if (items.Count == 0) return lines.Select(_ => (IReadOnlyList<LotQuantity>?)null).ToList();
        for (var i = 0; i < lines.Count; i++)
            if (items.ContainsKey(lines[i].ItemId) && lines[i].Lots is { Count: > 1 } many && many.Any(l => l.Quantity is null))
                throw new DomainException($"ردیف {i + 1}: ردیفی که چند سری دارد، مقدار هر سری را لازم دارد.");

        if (type.IsReturn()) return await ReturnAsync(type, docId, lines, items, ct);
        return type.IsReceipt() ? await InboundAsync(type, date, docId, lines, items, ct) : await OutboundAsync(type, date, warehouseId, docId, lines, items, ct);
    }

    // ---------------- ورود ----------------

    private async Task<List<IReadOnlyList<LotQuantity>?>> InboundAsync(StockDocType type, DateOnly date, long docId, List<StockLineRequest> lines, Dictionary<int, Tracked> items, CancellationToken ct)
    {
        await uow.LockAsync("lots", ct); // دو رسید هم‌زمان با یک شماره سری تازه
        var ids = items.Keys.ToList();
        var lots = await db.Lots.Where(l => ids.Contains(l.ItemId)).ToListAsync(ct);
        var byNo = lots.ToDictionary(l => (l.ItemId, l.LotNo), new LotNoComparer());
        var picked = new List<List<(Lot Lot, decimal Quantity)>?>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, row) = (lines[i], i + 1);
            if (!items.TryGetValue(line.ItemId, out var item)) { picked.Add(null); continue; }
            if (line.Lots is not { Count: > 0 } inputs) throw new DomainException($"ردیف {row}: «{item.Title}» سری ساخت دارد؛ شماره سری را وارد کنید.");
            var result = new List<(Lot, decimal)>();
            foreach (var input in inputs)
            {
                var lot = input.LotId is int id
                    ? lots.FirstOrDefault(l => l.Id == id && l.ItemId == item.Id) ?? throw new DomainException($"ردیف {row}: سری ساخت «{item.Title}» پیدا نشد.")
                    : await FindOrCreateAsync(type, date, docId, row, item, input, byNo, ct);
                result.Add((lot, Math.Round(input.Quantity ?? line.Quantity, 6)));
            }
            picked.Add(result);
        }
        await db.SaveChangesAsync(ct); // شناسه سری‌های تازه
        return picked.Select(p => (IReadOnlyList<LotQuantity>?)p?.Select(x => new LotQuantity(x.Lot.Id, x.Quantity)).ToList()).ToList();
    }

    private async Task<Lot> FindOrCreateAsync(StockDocType type, DateOnly date, long docId, int row, Tracked item, LotInput input, Dictionary<(int, string), Lot> byNo, CancellationToken ct)
    {
        var no = PersianText.NormalizeOrNull(input.LotNo) ?? throw new DomainException($"ردیف {row}: شماره سری ساخت «{item.Title}» را وارد کنید.");
        DateOnly? production = Parse(input.ProductionDate, row, "تاریخ تولید"), expiry = Parse(input.ExpiryDate, row, "تاریخ انقضا");
        if (expiry is null && production is { } made && item.Tracking == LotTracking.LotExpiry && item.ShelfLife is int days) expiry = made.AddDays(days);

        if (byNo.TryGetValue((item.Id, no), out var lot))
        {
            var changed = production is not null && lot.ProductionDate != production || expiry is not null && lot.ExpiryDate != expiry;
            if (changed && (lot.ExpiryDate is not null || lot.ProductionDate is not null) && await db.LotMoves.AnyAsync(m => m.LotId == lot.Id && m.DocId != docId, ct))
                throw new DomainException($"ردیف {row}: سری «{no}» «{item.Title}» قبلاً با {Dates(lot)} ثبت شده است؛ اگر آن تاریخ اشتباه است از صفحه «سری‌های ساخت» اصلاحش کنید.");
            if (changed) lot.SetDates(production ?? lot.ProductionDate, expiry ?? lot.ExpiryDate);
        }
        else
        {
            var status = item.Quarantine && type is StockDocType.PurchaseReceipt or StockDocType.ProductionReceipt ? LotStatus.Quarantine : LotStatus.Free;
            byNo[(item.Id, no)] = lot = new Lot(item.Id, no, production, expiry, status, user.UserId, clock.GetUtcNow().UtcDateTime);
            db.Add(lot);
        }
        if (item.Tracking == LotTracking.LotExpiry && lot.ExpiryDate is null && !lot.IsLegacy)
            throw new DomainException($"ردیف {row}: تاریخ انقضای سری «{no}» را وارد کنید{(item.ShelfLife is null ? "" : " (یا تاریخ تولید تا از عمر مفید حساب شود)")}.");
        if (lot.IsExpiredOn(date) && type == StockDocType.PurchaseReceipt)
            confirmations.Demand($"lot-expired-in:{item.Id}:{no}", $"سری «{no}» «{item.Title}» در تاریخ رسید منقضی شده است ({PersianDate.ToPersian(lot.ExpiryDate!.Value)}). باز هم ثبت شود؟");
        return lot;
    }

    private static DateOnly? Parse(string? value, int row, string label) =>
        string.IsNullOrWhiteSpace(value) ? null : PersianDate.TryParse(value, out var d) ? d : throw new DomainException($"ردیف {row}: {label} سری نامعتبر است.");

    private static string Dates(Lot l) => string.Join("، ", new[]
    {
        l.ProductionDate is { } p ? $"تولید {PersianDate.ToPersian(p)}" : null, l.ExpiryDate is { } e ? $"انقضای {PersianDate.ToPersian(e)}" : null,
    }.OfType<string>());

    // ---------------- خروج ----------------

    private async Task<List<IReadOnlyList<LotQuantity>?>> OutboundAsync(StockDocType type, DateOnly date, int warehouseId, long docId, List<StockLineRequest> lines, Dictionary<int, Tracked> items, CancellationToken ct)
    {
        var ids = items.Keys.ToList();
        var lots = await db.Lots.AsNoTracking().Where(l => ids.Contains(l.ItemId)).ToListAsync(ct);
        var available = await AvailableAsync(db, ids, warehouseId, date, docId, ct);
        var result = new IReadOnlyList<LotQuantity>?[lines.Count];

        void Take(Lot lot, decimal quantity, int row)
        {
            var left = available.GetValueOrDefault(lot.Id);
            if (quantity > left) throw new DomainException($"ردیف {row}: از سری «{lot.LotNo}» «{items[lot.ItemId].Title}» در این انبار و تاریخ {left:#,0.######} قابل برداشت است.");
            available[lot.Id] = left - quantity;
        }

        // اول ردیف‌هایی که کاربر سری‌شان را گفته، بعد خودکارها از باقی‌مانده
        for (var i = 0; i < lines.Count; i++)
        {
            if (!items.TryGetValue(lines[i].ItemId, out var item) || lines[i].Lots is not { Count: > 0 } inputs) continue;
            var chosen = new List<LotQuantity>();
            foreach (var input in inputs)
            {
                var no = PersianText.NormalizeOrNull(input.LotNo);
                var lot = lots.FirstOrDefault(l => l.ItemId == item.Id && (input.LotId is int id ? l.Id == id : string.Equals(l.LotNo, no, StringComparison.OrdinalIgnoreCase)))
                          ?? throw new DomainException($"ردیف {i + 1}: سری ساخت {(no is null ? "" : $"«{no}» ")}«{item.Title}» پیدا نشد.");
                var quantity = Math.Round(input.Quantity ?? lines[i].Quantity, 6);
                CheckUsable(type, date, lot, item.Title, i + 1);
                Take(lot, quantity, i + 1);
                chosen.Add(new LotQuantity(lot.Id, quantity));
            }
            result[i] = chosen;
        }
        for (var i = 0; i < lines.Count; i++)
        {
            if (result[i] is not null || !items.TryGetValue(lines[i].ItemId, out var item)) continue;
            var needed = Math.Round(lines[i].Quantity, 6);
            var mine = Fefo(lots.Where(l => l.ItemId == item.Id && available.GetValueOrDefault(l.Id) > 0)).ToList();
            var usable = mine.Where(l => l.Status == LotStatus.Free && !l.IsExpiredOn(date)).ToList();
            if (type == StockDocType.TransferIssue) usable = [.. usable, .. mine.Except(usable)]; // جابه‌جایی کالای قرنطینه یا منقضی آزاد است
            var chosen = new List<LotQuantity>();
            foreach (var lot in usable)
            {
                if (needed <= 0) break;
                var take = Math.Min(available[lot.Id], needed);
                Take(lot, take, i + 1);
                chosen.Add(new LotQuantity(lot.Id, take));
                needed -= take;
            }
            if (needed > 0)
            {
                var other = mine.Except(usable).Sum(l => available.GetValueOrDefault(l.Id));
                throw new DomainException($"ردیف {i + 1}: از «{item.Title}» در این انبار و تاریخ {lines[i].Quantity - needed:#,0.######} قابل برداشت است؛ {needed:#,0.######} کم می‌آید" +
                                          (other > 0 ? $" ({other:#,0.######} هم منقضی، قرنطینه یا مسدود است)." : "."));
            }
            result[i] = chosen;
        }
        return [.. result];
    }

    /// <summary>ترتیب برداشت: نزدیک‌ترین انقضا؛ بی‌انقضا (موجودی پیش از رهگیری) اول.</summary>
    internal static IEnumerable<Lot> Fefo(IEnumerable<Lot> lots) => lots.OrderBy(l => l.ExpiryDate ?? DateOnly.MinValue).ThenBy(l => l.IsLegacy ? 0 : 1).ThenBy(l => l.ProductionDate ?? DateOnly.MinValue).ThenBy(l => l.Id);

    private void CheckUsable(StockDocType type, DateOnly date, Lot lot, string item, int row)
    {
        if (type is not (StockDocType.SalesIssue or StockDocType.ProductionIssue or StockDocType.Consumption)) return;
        if (lot.Status != LotStatus.Free)
        {
            var state = lot.Status == LotStatus.Blocked ? "مسدود است" : "در قرنطینه است";
            if (type != StockDocType.Consumption) throw new DomainException($"ردیف {row}: سری «{lot.LotNo}» «{item}» {state} و فروخته یا مصرف نمی‌شود؛ اول در «سری‌های ساخت» آزادش کنید.");
            confirmations.Demand($"lot-held:{lot.Id}", $"سری «{lot.LotNo}» «{item}» {state}. حواله مصرف آن ثبت شود؟");
        }
        if (!lot.IsExpiredOn(date) || type == StockDocType.Consumption) return; // امحا و مصرف داخلی کالای منقضی با حواله مصرف است
        var expired = $"سری «{lot.LotNo}» «{item}» در {PersianDate.ToPersian(lot.ExpiryDate!.Value)} منقضی شده است";
        if (!access.Has(InventoryPermissions.UseExpired)) throw new DomainException($"ردیف {row}: {expired}؛ برای فروش یا مصرفش مجوز لازم است.");
        confirmations.Demand($"lot-expired:{lot.Id}", $"{expired}. باز هم ثبت شود؟");
    }

    /// <summary>مقدار قابل برداشت هر سری: کمترین مانده از آن تاریخ به بعد، تا حواله‌های تاریخ‌های بعد منفی نشوند.</summary>
    internal static async Task<Dictionary<int, decimal>> AvailableAsync(IInventoryDbContext db, IReadOnlyCollection<int> itemIds, int warehouseId, DateOnly date, long exceptDocId, CancellationToken ct)
    {
        var moves = await db.LotMoves.Where(m => itemIds.Contains(m.ItemId) && m.WarehouseId == warehouseId && m.DocId != exceptDocId)
            .GroupBy(m => new { m.LotId, m.DocDate }).Select(g => new { g.Key.LotId, g.Key.DocDate, Qty = g.Sum(m => m.Quantity) }).ToListAsync(ct);
        return moves.GroupBy(m => m.LotId).ToDictionary(g => g.Key, g =>
        {
            var balance = g.Where(m => m.DocDate <= date).Sum(m => m.Qty);
            var min = balance;
            foreach (var m in g.Where(m => m.DocDate > date).OrderBy(m => m.DocDate)) min = Math.Min(min, balance += m.Qty);
            return Math.Max(min, 0);
        });
    }

    // ---------------- برگشت ----------------

    /// <summary>سری‌های هر ردیف مبدأ با مانده قابل برگشت.</summary>
    internal async Task<Dictionary<long, List<(int LotId, decimal Remaining)>>> ReturnableAsync(IReadOnlyCollection<long> sourceIds, long exceptDocId, CancellationToken ct)
    {
        var sources = await db.StockDocs.AsNoTracking().SelectMany(d => d.Lines).Where(l => sourceIds.Contains(l.Id)).SelectMany(l => l.Lots.Select(k => new { l.Id, k.LotId, k.Quantity })).ToListAsync(ct);
        var returned = (await db.StockDocs.AsNoTracking().Where(d => d.Id != exceptDocId).SelectMany(d => d.Lines).Where(l => l.SourceLineId != null && sourceIds.Contains(l.SourceLineId.Value))
            .SelectMany(l => l.Lots.Select(k => new { Source = l.SourceLineId!.Value, k.LotId, k.Quantity })).ToListAsync(ct)).ToLookup(x => (x.Source, x.LotId), x => x.Quantity);
        return sources.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.Select(s => (s.LotId, s.Quantity - returned[(s.Id, s.LotId)].Sum())).Where(x => x.Item2 > 0).ToList());
    }

    private async Task<List<IReadOnlyList<LotQuantity>?>> ReturnAsync(StockDocType type, long docId, List<StockLineRequest> lines, Dictionary<int, Tracked> items, CancellationToken ct)
    {
        var sources = await ReturnableAsync(lines.Where(l => l.SourceLineId is not null).Select(l => l.SourceLineId!.Value).Distinct().ToList(), docId, ct);
        var ids = items.Keys.ToList();
        var numbers = await db.Lots.AsNoTracking().Where(l => ids.Contains(l.ItemId)).Select(l => new { l.Id, l.ItemId, l.LotNo }).ToListAsync(ct);
        return lines.Select((line, i) =>
        {
            if (!items.TryGetValue(line.ItemId, out var item)) return null;
            var source = line.SourceLineId is long id ? sources.GetValueOrDefault(id) ?? [] : [];
            var quantity = Math.Round(line.Quantity, 6);
            if (line.Lots is not { Count: > 0 } inputs)
            {
                if (source.Count == 1) inputs = [new LotInput(LotId: source[0].LotId, Quantity: quantity)];
                else if (source.Sum(s => s.Remaining) == quantity) inputs = source.Select(s => new LotInput(LotId: s.LotId, Quantity: s.Remaining)).ToList();
                else throw new DomainException($"ردیف {i + 1}: «{item.Title}» از چند سری بوده است؛ مشخص کنید از هر سری چقدر برمی‌گردد.");
            }
            return (IReadOnlyList<LotQuantity>?)inputs.Select(input =>
            {
                var no = PersianText.NormalizeOrNull(input.LotNo);
                var lot = numbers.FirstOrDefault(n => n.ItemId == item.Id && (input.LotId is int lotId ? n.Id == lotId : string.Equals(n.LotNo, no, StringComparison.OrdinalIgnoreCase)));
                var remaining = lot is null ? 0 : source.FirstOrDefault(s => s.LotId == lot.Id).Remaining;
                var take = Math.Round(input.Quantity ?? quantity, 6);
                if (lot is null || take > remaining)
                    throw new DomainException($"ردیف {i + 1}: از سری «{lot?.LotNo ?? no}» «{item.Title}» در {type.SourceType()!.Value.Title()} مبدأ {remaining:#,0.######} قابل برگشت است.");
                return new LotQuantity(lot.Id, take);
            }).ToList();
        }).ToList();
    }

    // ---------------- کنترل مانده ----------------

    /// <summary>مانده هیچ سری با سند تازه یا اصلاح‌شده (یا حذفش) منفی نشود؛ گردش‌های قبلی خود سند حساب نمی‌شود.</summary>
    /// <param name="before">سری‌هایی که سند پیش از اصلاح داشت.</param>
    internal async Task EnsureBalancesAsync(StockDoc doc, bool deleted, IReadOnlyCollection<int> before, CancellationToken ct)
    {
        var sign = doc.IsReceipt ? 1 : -1;
        var added = deleted ? [] : doc.Lines.SelectMany(l => l.Lots).GroupBy(k => k.LotId).ToDictionary(g => g.Key, g => sign * g.Sum(k => k.Quantity));
        var ids = added.Keys.Concat(doc.IsReceipt ? before : []).Distinct().ToList();
        if (ids.Count == 0) return;
        var moves = (await db.LotMoves.Where(m => ids.Contains(m.LotId) && m.WarehouseId == doc.WarehouseId && m.DocId != doc.Id)
            .GroupBy(m => new { m.LotId, m.DocDate }).Select(g => new { g.Key.LotId, g.Key.DocDate, Qty = g.Sum(m => m.Quantity) }).ToListAsync(ct))
            .Select(m => (m.LotId, Date: m.DocDate, m.Qty)).Concat(added.Select(a => (LotId: a.Key, Date: doc.DocDate, Qty: a.Value)));
        foreach (var lot in moves.GroupBy(m => m.LotId))
        {
            decimal balance = 0;
            foreach (var day in lot.GroupBy(m => m.Date).OrderBy(g => g.Key))
            {
                balance += day.Sum(m => m.Qty);
                if (balance >= 0) continue;
                var info = await db.Lots.Where(l => l.Id == lot.Key).Select(l => new { l.LotNo, Item = db.Items.Where(i => i.Id == l.ItemId).Select(i => i.Title).First() }).FirstAsync(ct);
                throw new DomainException($"موجودی سری «{info.LotNo}» «{info.Item}» در این انبار در تاریخ {PersianDate.ToPersian(day.Key)} به {balance:#,0.######} می‌رسد؛ از این سری خارج شده است.");
            }
        }
    }

    /// <summary>سری‌هایی که دیگر در هیچ سند انبار و انبارگردانی نیستند (رسید حذف یا اصلاح شده) پاک می‌شوند.</summary>
    internal async Task CleanupAsync(IReadOnlyCollection<int> lotIds, CancellationToken ct)
    {
        if (lotIds.Count == 0) return;
        var used = (await db.LotMoves.Where(m => lotIds.Contains(m.LotId)).Select(m => m.LotId).Distinct().ToListAsync(ct))
            .Concat(await db.StockCounts.SelectMany(c => c.Lines).Where(l => l.LotId != null && lotIds.Contains(l.LotId.Value)).Select(l => l.LotId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        var ids = lotIds.Where(id => !used.Contains(id)).ToList();
        var orphans = await db.Lots.Where(l => ids.Contains(l.Id) && !l.IsLegacy).ToListAsync(ct);
        if (orphans.Count == 0) return;
        foreach (var lot in orphans) db.Remove(lot);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>موجودی غیرقابل فروش امروز (منقضی، قرنطینه، مسدود) هر کالا در هر انبار.</summary>
    internal static async Task<Dictionary<(int ItemId, int WarehouseId), decimal>> HeldAsync(IInventoryDbContext db, IReadOnlyCollection<int>? itemIds, DateOnly date, CancellationToken ct) =>
        await db.LotMoves.Where(m => (itemIds == null || itemIds.Contains(m.ItemId)) && (m.Status != LotStatus.Free || m.ExpiryDate < date))
            .GroupBy(m => new { m.ItemId, m.WarehouseId }).Select(g => new { g.Key.ItemId, g.Key.WarehouseId, Qty = g.Sum(m => m.Quantity) }).Where(x => x.Qty != 0)
            .ToDictionaryAsync(x => (x.ItemId, x.WarehouseId), x => x.Qty, ct);

    /// <summary>سری‌های ردیف‌ها برای نمایش.</summary>
    internal static async Task<Dictionary<long, List<LineLotDto>>> OfLinesAsync(IInventoryDbContext db, IReadOnlyCollection<long> lineIds, CancellationToken ct)
    {
        var rows = await db.LotMoves.Where(m => lineIds.Contains(m.LineId)).Join(db.Lots, m => m.LotId, l => l.Id, (m, l) => new { m.LineId, m.Quantity, Lot = l }).ToListAsync(ct);
        return rows.GroupBy(r => r.LineId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Lot.ExpiryDate).ThenBy(r => r.Lot.Id).Select(r => Dto(r.Lot, Math.Abs(r.Quantity))).ToList());
    }

    internal static LineLotDto Dto(Lot l, decimal quantity) =>
        new(l.Id, l.LotNo, quantity, l.ProductionDate is { } p ? PersianDate.ToPersian(p) : null, l.ExpiryDate is { } e ? PersianDate.ToPersian(e) : null, l.Status);

    /// <summary>شماره سری مثل دیتابیس به بزرگی و کوچکی حروف حساس نیست.</summary>
    private sealed class LotNoComparer : IEqualityComparer<(int, string)>
    {
        public bool Equals((int, string) x, (int, string) y) => x.Item1 == y.Item1 && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((int, string) o) => HashCode.Combine(o.Item1, StringComparer.OrdinalIgnoreCase.GetHashCode(o.Item2));
    }
}
