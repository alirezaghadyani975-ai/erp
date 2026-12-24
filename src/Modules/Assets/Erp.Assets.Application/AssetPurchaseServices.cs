using Erp.Assets.Contracts;
using Erp.Assets.Domain;
using Erp.Inventory.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Assets.Application;

/// <summary>صدور و هماهنگ کردن کارت اموال با فاکتور خرید و برگشت از خرید (سند حسابداری همان سند فاکتور است).</summary>
public class AssetCards(IAssetsDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock) : IAssetCards
{
    public async Task SyncInvoiceAsync(AssetPurchase purchase, CancellationToken ct)
    {
        var cards = await db.Assets.Where(a => a.PurchaseInvoiceId == purchase.InvoiceId).ToListAsync(ct);
        if (cards.Count == 0 && purchase.Lines.Count == 0) return;
        var ids = cards.Select(a => a.Id).ToList();
        var docs = await db.Docs.Where(d => ids.Contains(d.AssetId) && d.Kind == AssetDocKind.Acquire).ToDictionaryAsync(d => d.AssetId, ct);

        var kept = purchase.Lines.Select(l => l.ReceiptLineId).ToHashSet();
        await RemoveAsync(cards.Where(a => !kept.Contains(a.ReceiptLineId!.Value)).ToList(), docs, ct);

        var typeIds = purchase.Lines.Select(l => l.AssetTypeId).Distinct().ToList();
        var types = await db.Groups.AsNoTracking().Where(g => typeIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, ct);
        var year = (short)PersianDate.PersianYear(purchase.Date);
        var limit = (await db.Limits.AsNoTracking().FirstOrDefaultAsync(l => l.PersianYear == year, ct))?.Limit;
        await uow.LockAsync("code:Asset", ct);
        await uow.LockAsync("no:AssetDoc", ct);
        var code = await AssetService.LastCodeAsync(db, ct);
        var docNo = await db.Docs.MaxAsync(d => (int?)d.DocNo, ct) ?? 0;
        var now = clock.GetUtcNow().UtcDateTime;
        var created = new List<(Asset Card, decimal Cost)>();
        foreach (var line in purchase.Lines)
        {
            var type = types.GetValueOrDefault(line.AssetTypeId) ?? throw new DomainException($"نوع دارایی «{line.Title}» پیدا نشد.");
            // بهای هر عدد به ریال گرد می‌شود و آخری باقی را می‌گیرد تا جمع کارت‌ها همان مبلغ فاکتور باشد
            var unit = Math.Round(line.Amount / line.Quantity, 0, MidpointRounding.AwayFromZero);
            for (var no = 1; no <= line.Quantity; no++)
            {
                var cost = no == line.Quantity ? line.Amount - unit * (line.Quantity - 1) : unit;
                if (cost <= 0) throw new DomainException($"مبلغ «{line.Title}» برای صدور کارت اموال باید بزرگتر از صفر باشد.");
                if (cards.FirstOrDefault(a => a.ReceiptLineId == line.ReceiptLineId && a.UnitNo == no) is { } card)
                {
                    var doc = docs[card.Id];
                    if (doc.Amount != cost && card.Status != AssetStatus.InStock)
                        throw new DomainException($"کارت اموال {card.Code} «{card.Title}» از همین فاکتور تحویل شده است و بهایش عوض نمی‌شود؛ اول در کارت «برگشت به انبار» را بزنید.");
                    doc.SetCost(purchase.Date, AssetFunding.PurchaseInvoice, cost, 0, purchase.SupplierId, purchase.InvoiceNo, null, doc.Description);
                    continue;
                }
                // دارایی زیر حد نصاب یک‌جا، وگرنه روش نوع؛ هنگام تحویل قابل تغییر است
                var method = type.Method != DepreciationMethod.None && cost < limit ? DepreciationMethod.Immediate : type.Method;
                created.Add((Asset.FromPurchase((++code).ToString("00000"), line.Title, type, method, purchase.InvoiceId, line.ReceiptLineId, no, user.UserId, now), cost));
            }
        }
        foreach (var (card, _) in created) db.Add(card);
        await db.SaveChangesAsync(ct); // شناسه کارت‌ها برای رویداد تحصیل
        foreach (var (card, cost) in created)
        {
            var doc = new AssetDoc(card.Id, ++docNo, AssetDocKind.Acquire, user.UserId, now);
            doc.SetCost(purchase.Date, AssetFunding.PurchaseInvoice, cost, 0, purchase.SupplierId, purchase.InvoiceNo, null, $"فاکتور خرید {purchase.InvoiceDocNo:000000}");
            db.Add(doc);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveInvoiceAsync(long invoiceId, CancellationToken ct)
    {
        var cards = await db.Assets.Where(a => a.PurchaseInvoiceId == invoiceId).ToListAsync(ct);
        if (cards.Count == 0) return;
        var ids = cards.Select(a => a.Id).ToList();
        var docs = await db.Docs.Where(d => ids.Contains(d.AssetId) && d.Kind == AssetDocKind.Acquire).ToDictionaryAsync(d => d.AssetId, ct);
        await RemoveAsync(cards, docs, ct);
    }

    public async Task SyncReturnAsync(long returnId, DateOnly date, IReadOnlyList<AssetReturnLine> lines, CancellationToken ct)
    {
        await RemoveReturnAsync(returnId, ct);
        if (lines.Count == 0) return;
        await uow.LockAsync("no:AssetDoc", ct);
        var docNo = await db.Docs.MaxAsync(d => (int?)d.DocNo, ct) ?? 0;
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var line in lines.GroupBy(l => l.ReceiptLineId).Select(g => (ReceiptLineId: g.Key, Quantity: g.Sum(l => l.Quantity))))
        {
            var cards = await db.Assets.Where(a => a.ReceiptLineId == line.ReceiptLineId && a.Status == AssetStatus.InStock).OrderByDescending(a => a.UnitNo).Take(line.Quantity).ToListAsync(ct);
            if (cards.Count < line.Quantity)
                throw new DomainException($"از این ردیف فقط {cards.Count} کارت اموالِ تحویل‌نشده در انبار است و {line.Quantity} عدد برگشت نمی‌خورد؛ اول در کارت‌های تحویل‌شده «برگشت به انبار» را بزنید.");
            foreach (var card in cards)
            {
                var cost = await db.Docs.Where(d => d.AssetId == card.Id && d.Kind == AssetDocKind.Acquire).Select(d => d.Amount).FirstAsync(ct);
                var doc = new AssetDoc(card.Id, ++docNo, AssetDocKind.Returned, user.UserId, now);
                doc.SetReturned(date, returnId, cost);
                card.SetStatus(AssetStatus.Out);
                db.Add(doc);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveReturnAsync(long returnId, CancellationToken ct)
    {
        var docs = await db.Docs.Where(d => d.PurchaseReturnId == returnId).ToListAsync(ct);
        if (docs.Count == 0) return;
        var ids = docs.Select(d => d.AssetId).ToList();
        foreach (var card in await db.Assets.Where(a => ids.Contains(a.Id)).ToListAsync(ct)) card.SetStatus(AssetStatus.InStock);
        foreach (var doc in docs) db.Remove(doc);
        await db.SaveChangesAsync(ct);
    }

    private async Task RemoveAsync(List<Asset> cards, Dictionary<int, AssetDoc> acquires, CancellationToken ct)
    {
        if (cards.Count == 0) return;
        if (cards.FirstOrDefault(c => c.Status != AssetStatus.InStock) is { } used)
            throw new DomainException($"کارت اموال {used.Code} «{used.Title}» از این فاکتور صادر و تحویل شده است؛ اول در کارت «برگشت به انبار» را بزنید.");
        foreach (var card in cards) db.Remove(acquires[card.Id]);
        await db.SaveChangesAsync(ct); // رویداد پیش از خود کارت
        foreach (var card in cards) db.Remove(card);
        await db.SaveChangesAsync(ct);
    }
}

/// <param name="Method">null = همان پیشنهاد روی هر کارت (تحویل چند کارت با هم).</param>
public sealed record DeliverAssetRequest(string Date, int? CenterId, int? LocationId = null, int? CustodianId = null, DepreciationMethod? Method = null, int? LifeMonths = null, decimal? AnnualRate = null,
    decimal SalvageValue = 0, int? WarehouseId = null);

public sealed record AssetCardDto(int Id, string Code, string Title, AssetStatus Status);

/// <summary>تحویل دارایی خریداری‌شده از انبار و شروع بهره‌برداری، با حواله انبار؛ و برگشت از آن.</summary>
public class AssetDeliveryService(IAssetsDbContext db, IAssetStock stock, IUnitOfWork uow, TimeProvider clock, IAccessControl access)
{
    /// <summary>کارت‌های صادرشده از یک فاکتور خرید؛ بدون مجوز دیدن دارایی، خالی.</summary>
    public async Task<List<AssetCardDto>> OfInvoiceAsync(long invoiceId, CancellationToken ct) => !access.Has(AssetPermissions.View) ? []
        : await db.Assets.AsNoTracking().Where(a => a.PurchaseInvoiceId == invoiceId).OrderBy(a => a.Code).Select(a => new AssetCardDto(a.Id, a.Code, a.Title, a.Status)).ToListAsync(ct);

    public async Task DeliverAsync(IReadOnlyCollection<int> assetIds, DeliverAssetRequest r, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Events);
        if (assetIds.Count == 0) throw new DomainException("کارتی انتخاب نشده است.");
        var date = PersianDate.Parse(r.Date);
        if (r.CenterId is int c && await db.Centers.FirstOrDefaultAsync(x => x.Id == c, ct) is not { IsActive: true }) throw new DomainException("مرکز هزینه پیدا نشد یا غیرفعال است.");
        if (r.LocationId is int l && !await db.Locations.AnyAsync(x => x.Id == l, ct)) throw new DomainException("محل استقرار پیدا نشد.");
        if (r.CustodianId is int p && await db.Persons.FirstOrDefaultAsync(x => x.Id == p, ct) is not { IsActive: true }) throw new DomainException("تحویل‌گیرنده پیدا نشد یا غیرفعال است.");
        await using var tx = await uow.BeginAsync(ct);
        foreach (var id in assetIds.Distinct().Order())
        {
            var asset = await LoadAsync(id, ct);
            if (asset.Status != AssetStatus.InStock) throw new DomainException($"کارت {asset.Code} «{asset.Title}» در انبار نیست و تحویل نمی‌شود.");
            var acquire = await db.Docs.FirstAsync(d => d.AssetId == id && d.Kind == AssetDocKind.Acquire, ct);
            var group = await db.Groups.AsNoTracking().FirstAsync(g => g.Id == asset.GroupId, ct);
            var method = r.Method ?? asset.Method;
            if (method != DepreciationMethod.None && group.AccumulatedAccountId is null) throw new DomainException($"نوع «{group.Title}» استهلاک ندارد؛ روش را «بدون استهلاک» بگذارید.");
            if (method != DepreciationMethod.None && r.CenterId is null) throw new DomainException("مرکز هزینه دارایی استهلاک‌پذیر الزامی است.");
            var (life, rate) = r.Method is null ? (asset.LifeMonths, asset.AnnualRate) : (r.LifeMonths, r.AnnualRate);
            if (r.Method is null && (method == DepreciationMethod.StraightLine && life is null || method == DepreciationMethod.Declining && rate is null))
                throw new DomainException($"عمر یا نرخ کارت {asset.Code} «{asset.Title}» وارد نشده است؛ این کارت را جدا تحویل دهید.");
            asset.Deliver(method, life, rate, r.Method is null ? 0 : r.SalvageValue, date, acquire.DocDate, acquire.Amount);
            asset.Place(r.CenterId, r.LocationId, r.CustodianId);
            acquire.SetPlace(acquire.DocDate, r.CenterId, r.LocationId, r.CustodianId, acquire.Description);
            asset.Touch(clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(ct);
            var receipt = await db.ReceiptLines.FirstAsync(x => x.Id == asset.ReceiptLineId, ct);
            await stock.IssueAsync(receipt.ItemId, r.WarehouseId ?? receipt.WarehouseId, date, asset.Id, $"تحویل دارایی {asset.Code}", ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>برگشت به انبار: حواله تحویل حذف و کارت دوباره «در انبار» می‌شود؛ فقط پیش از اولین استهلاک یا رویداد.</summary>
    public async Task ReturnToStockAsync(int assetId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Events);
        await using var tx = await uow.BeginAsync(ct);
        var asset = await LoadAsync(assetId, ct);
        if (asset.PurchaseInvoiceId is null || asset.Status != AssetStatus.InUse) throw new DomainException("فقط دارایی خریداری‌شده از انبار که در اختیار است به انبار برمی‌گردد.");
        if (await db.Docs.AnyAsync(d => d.AssetId == assetId && d.Kind != AssetDocKind.Acquire, ct)) throw new DomainException("این دارایی مخارج یا جابه‌جایی دارد؛ اول آن رویدادها را حذف کنید.");
        if (await db.Runs.AnyAsync(x => x.Lines.Any(l => l.AssetId == assetId), ct)) throw new DomainException("برای این دارایی استهلاک محاسبه شده است؛ اول محاسبه‌های استهلاک را از آخر حذف کنید.");
        var acquire = await db.Docs.FirstAsync(d => d.AssetId == assetId, ct);
        var group = await db.Groups.AsNoTracking().FirstAsync(g => g.Id == asset.GroupId, ct);
        asset.BackToStock(group);
        acquire.SetPlace(acquire.DocDate, null, null, null, acquire.Description);
        asset.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await stock.RemoveAsync(assetId, ct);
        await tx.CommitAsync(ct);
    }

    private async Task<Asset> LoadAsync(int id, CancellationToken ct) => await db.Assets.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException($"دارایی با شناسه {id} پیدا نشد.");
}
