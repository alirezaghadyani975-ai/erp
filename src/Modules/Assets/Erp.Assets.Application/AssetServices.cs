using Erp.Accounting.Contracts;
using Erp.Assets.Domain;
using Erp.Costing.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Erp.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Erp.Assets.Application;

/// <summary>انواع دارایی. نوع دارای دارایی حذف نمی‌شود و معین و عاملش (که سندها با آن خورده) عوض نمی‌شود.</summary>
public class AssetGroupService(IAssetsDbContext db, IAccessControl access)
{
    /// <summary>فهرست انواع (آزاد؛ فرم دارایی و گزارش‌ها لازمش دارند).</summary>
    public async Task<List<AssetGroupDto>> GetAllAsync(bool includeInactive, CancellationToken ct)
    {
        var groups = await db.Groups.AsNoTracking().Where(g => includeInactive || g.IsActive).OrderBy(g => g.Id).ToListAsync(ct);
        var accountIds = groups.Select(g => g.AssetAccountId).Concat(groups.SelectMany(g => new[] { g.AccumulatedAccountId, g.ExpenseAccountId }).OfType<int>()).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Code} - {a.Title}", ct);
        var factors = await db.Factors.Where(f => f.Nature == CostNature.Depreciation).ToDictionaryAsync(f => f.Id, f => f.Title, ct);
        var counts = await db.Assets.GroupBy(a => a.GroupId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return groups.Select(g => new AssetGroupDto(g.Id, g.Title, g.AssetAccountId, accounts.GetValueOrDefault(g.AssetAccountId, "?"),
            g.AccumulatedAccountId, g.AccumulatedAccountId is int a ? accounts.GetValueOrDefault(a) : null, g.CostFactorId, g.CostFactorId is int f ? factors.GetValueOrDefault(f) : null,
            g.IsIntangible, g.Method, g.LifeMonths, g.AnnualRate, g.IsActive, counts.GetValueOrDefault(g.Id),
            g.ExpenseAccountId, g.ExpenseAccountId is int e ? accounts.GetValueOrDefault(e) : null, g.RateNote)).ToList();
    }

    public async Task<int> SaveAsync(int? id, SaveAssetGroupRequest r, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Groups);
        AssetGroup group;
        if (id is int existing)
        {
            group = await db.Groups.FirstOrDefaultAsync(g => g.Id == existing, ct) ?? throw new NotFoundException("نوع دارایی پیدا نشد.");
            var before = (group.AssetAccountId, group.AccumulatedAccountId, group.IsIntangible);
            group.Update(r.Title, r.AssetAccountId, r.AccumulatedAccountId, r.CostFactorId, r.IsIntangible, r.Method, r.LifeMonths, r.AnnualRate, r.IsActive, r.ExpenseAccountId, r.RateNote);
            if (before != (group.AssetAccountId, group.AccumulatedAccountId, group.IsIntangible) && await db.Assets.AnyAsync(a => a.GroupId == group.Id, ct))
                throw new DomainException($"نوع «{group.Title}» دارایی دارد؛ معین دارایی و معین استهلاک انباشته‌اش (که سندها با آن خورده) عوض نمی‌شود. نوع تازه بسازید.");
        }
        else
        {
            group = new AssetGroup(r.Title, r.AssetAccountId, r.AccumulatedAccountId, r.CostFactorId, r.IsIntangible, r.Method, r.LifeMonths, r.AnnualRate, r.ExpenseAccountId, r.RateNote);
            db.Add(group);
        }
        foreach (var accountId in new[] { group.AssetAccountId, group.AccumulatedAccountId, group.ExpenseAccountId }.OfType<int>())
            if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.IsActive, ct)) throw new DomainException("معین انتخاب‌شده پیدا نشد یا غیرفعال است.");
        if (group.CostFactorId is int factorId && await db.Factors.FirstOrDefaultAsync(f => f.Id == factorId, ct) is not { Nature: CostNature.Depreciation })
            throw new DomainException("عامل هزینه نوع دارایی باید از گروه هزینه «استهلاک» باشد.");
        if (await db.Groups.AnyAsync(g => g.Id != group.Id && g.Title == group.Title, ct)) throw new DomainException($"نوع «{group.Title}» قبلاً تعریف شده است.");
        await db.SaveChangesAsync(ct);
        return group.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Groups);
        var group = await db.Groups.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("نوع دارایی پیدا نشد.");
        if (await db.Assets.AnyAsync(a => a.GroupId == id, ct)) throw new DomainException($"نوع «{group.Title}» دارایی دارد و حذف نمی‌شود؛ غیرفعالش کنید.");
        db.Remove(group);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>حد نصاب سال‌ها (آزاد؛ کارت دارایی با آن روش «زیر حد نصاب» را پیشنهاد می‌دهد).</summary>
    public async Task<List<SmallAssetLimitDto>> LimitsAsync(CancellationToken ct) =>
        (await db.Limits.AsNoTracking().OrderByDescending(l => l.PersianYear).ToListAsync(ct)).Select(l => new SmallAssetLimitDto(l.PersianYear, l.TradeLimit, l.Percent, l.Limit)).ToList();

    public async Task SaveLimitAsync(short year, decimal tradeLimit, decimal percent, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Groups);
        if (await db.Limits.FirstOrDefaultAsync(l => l.PersianYear == year, ct) is { } limit) limit.Set(tradeLimit, percent);
        else db.Add(new SmallAssetLimit(year, tradeLimit, percent));
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteLimitAsync(short year, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Groups);
        db.Remove(await db.Limits.FirstOrDefaultAsync(l => l.PersianYear == year, ct) ?? throw new NotFoundException($"حد نصاب سال {year} پیدا نشد."));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// دارایی ثابت: ثبت با سند تحصیل، مخارج بعدی، جابه‌جایی، فروش و کنارگذاری. فرم و سند حسابداری‌اش در یک تراکنش ثبت می‌شوند.
/// مشخصات مالی فقط تا وقتی استهلاک یا رویدادی ندارد عوض می‌شود.
/// </summary>
public class AssetService(IAssetsDbContext db, IVoucherPosting posting, IInvoiceSettlements settlements, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access,
    Confirmations confirmations)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<List<AssetListItemDto>> ListAsync(string? term, int? groupId, int? centerId, bool includeOut, CancellationToken ct)
    {
        access.Demand(AssetPermissions.View);
        var query = db.Assets.AsNoTracking();
        if (groupId is int g) query = query.Where(a => a.GroupId == g);
        if (centerId is int c) query = query.Where(a => a.CenterId == c);
        if (!includeOut) query = query.Where(a => a.Status != AssetStatus.Out);
        var rows = await query.Select(a => new
        {
            a.Id, a.Code, a.Title, a.Status, a.SerialNo, a.OpeningAccumulated,
            Group = db.Groups.Where(x => x.Id == a.GroupId).Select(x => x.Title).FirstOrDefault(),
            Center = db.Centers.Where(x => x.Id == a.CenterId).Select(x => x.Title).FirstOrDefault(),
            Location = db.Locations.Where(x => x.Id == a.LocationId).Select(x => x.Title).FirstOrDefault(),
            Custodian = db.Persons.Where(x => x.Id == a.CustodianId).Select(x => x.DisplayName).FirstOrDefault(),
            AcquiredOn = db.Docs.Where(d => d.AssetId == a.Id && d.Kind == AssetDocKind.Acquire).Select(d => d.DocDate).FirstOrDefault(),
            Cost = db.Docs.Where(d => d.AssetId == a.Id && (d.Kind == AssetDocKind.Acquire || d.Kind == AssetDocKind.Improve)).Sum(d => d.Amount),
            Lines = db.Runs.SelectMany(r => r.Lines).Where(l => l.AssetId == a.Id).Sum(l => l.Amount)
        }).OrderBy(a => a.Code).ToListAsync(ct);
        term = PersianText.NormalizeOrNull(term);
        return rows.Where(r => term is null || r.Code.Contains(term) || r.Title.Contains(term) || (r.SerialNo ?? "").Contains(term) || (r.Custodian ?? "").Contains(term) || (r.Location ?? "").Contains(term))
            .Select(r => new AssetListItemDto(r.Id, r.Code, r.Title, r.Group ?? "?", r.Center, r.Location, r.Custodian, PersianDate.ToPersian(r.AcquiredOn), r.Cost, r.OpeningAccumulated + r.Lines, r.Status, r.SerialNo))
            .ToList();
    }

    public async Task<AssetDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(AssetPermissions.View);
        var a = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException($"دارایی با شناسه {id} پیدا نشد.");
        var docs = await DocsAsync(id, false, ct);
        var lines = await db.Runs.AsNoTracking().SelectMany(r => r.Lines.Where(l => l.AssetId == id).Select(l => new { r.FiscalPeriodId, r.EndDate, l.Months, l.Amount, l.CenterId }))
            .OrderBy(l => l.EndDate).ToListAsync(ct);
        var periodIds = lines.Select(l => l.FiscalPeriodId).ToList();
        var periods = await db.Periods.Where(p => periodIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var locationIds = docs.Select(d => d.LocationId).OfType<int>().ToList();
        var locations = await db.Locations.Where(l => locationIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Title, ct);
        var personIds = docs.SelectMany(d => new[] { d.PersonId, d.CustodianId }).Append(a.CustodianId).OfType<int>().Distinct().ToList();
        var persons = await db.Persons.Where(p => personIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var vouchers = new Dictionary<long, PostedVoucher>();
        foreach (var type in new[] { AssetDoc.AcquireDocType, AssetDoc.OutDocType })
            foreach (var v in await posting.FindAsync(AssetDoc.Module, type, docs.Where(d => d.PostingDocType == type).Select(d => d.Id).ToList(), ct)) vouchers[v.Key] = v.Value;
        AssetDocDto Dto(AssetDoc d) => new(d.Id, d.DocNo, d.Kind, PersianDate.ToPersian(d.DocDate), d.Funding, d.Amount, d.VatAmount, d.PersonId, d.PersonId is int p ? persons.GetValueOrDefault(p) : null, d.InvoiceNo,
            d.AddedMonths, d.CenterId is int c ? centers.GetValueOrDefault(c) : null, d.LocationId is int l ? locations.GetValueOrDefault(l) : null, d.CustodianId is int u ? persons.GetValueOrDefault(u) : null,
            d.OutCost, d.OutAccumulated, d.Gain, d.Description, vouchers.GetValueOrDefault(d.Id) is { } v ? new AssetVoucherDto(v.VoucherId, v.TempNo, v.VoucherNo, v.Status) : null);
        var group = await db.Groups.Where(g => g.Id == a.GroupId).Select(g => g.Title).FirstAsync(ct);
        var invoiceNo = a.PurchaseInvoiceId is long inv ? await db.PurchaseInvoices.Where(i => i.Id == inv).Select(i => (int?)i.DocNo).FirstOrDefaultAsync(ct) : null;
        var warehouse = a.ReceiptLineId is long line ? await db.ReceiptLines.Where(l => l.Id == line).Select(l => l.WarehouseTitle).FirstOrDefaultAsync(ct) : null;
        return new AssetDto(a.Id, a.Code, a.Title, a.GroupId, group, a.Method, a.LifeMonths, a.AnnualRate, a.SalvageValue, Date(a.ServiceDate), Date(a.OpeningDate), a.OpeningAccumulated, a.SerialNo, a.Notes,
            a.CenterId, a.LocationId, a.CustodianId, a.CustodianId is int cu ? persons.GetValueOrDefault(cu) : null, a.Status, AssetBook.Cost(docs), a.OpeningAccumulated + lines.Sum(l => l.Amount),
            Dto(docs.Single(d => d.Kind == AssetDocKind.Acquire)), docs.Where(d => d.Kind != AssetDocKind.Acquire).Select(Dto).ToList(),
            lines.Select(l => new AssetDepreciationDto(periods.GetValueOrDefault(l.FiscalPeriodId, "?"), PersianDate.ToPersian(l.EndDate), l.Months, l.Amount, centers.GetValueOrDefault(l.CenterId, "?"))).ToList())
        { PurchaseInvoiceId = a.PurchaseInvoiceId, PurchaseInvoiceNo = invoiceNo, StockWarehouse = warehouse };

        static string? Date(DateOnly? d) => d is { } x ? PersianDate.ToPersian(x) : null;
    }

    /// <summary>شناسه دارایی یک رویداد (برای رفتن از فاکتور باز خزانه‌داری یا سند به خود دارایی).</summary>
    public async Task<int> AssetOfDocAsync(long docId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.View);
        return await db.Docs.Where(d => d.Id == docId).Select(d => (int?)d.AssetId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("رویداد دارایی پیدا نشد.");
    }

    public async Task<int> CreateAsync(SaveAssetRequest r, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Create);
        await using var tx = await uow.BeginAsync(ct);
        var asset = await CreateCoreAsync(r, ct);
        await tx.CommitAsync(ct);
        return asset.Id;
    }

    /// <summary>
    /// ورود گروهی از اکسل (دارایی‌های اول دوره یا ثبت‌شده با سند دستی): همه یا هیچ. خروجی: خطای هر سطر به ترتیب (null = بی‌خطا).
    /// </summary>
    public async Task<List<string?>> ImportAsync(List<SaveAssetRequest> rows, bool commit, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Create);
        await using var tx = await uow.BeginAsync(ct);
        var errors = new List<string?>(rows.Count);
        foreach (var r in rows)
        {
            try
            {
                if (r.Funding is AssetFunding.Supplier or AssetFunding.InProgress) throw new DomainException("از اکسل فقط دارایی اول دوره یا دارای سند دستی وارد می‌شود.");
                await CreateCoreAsync(r, ct);
                errors.Add(null);
            }
            catch (DomainException ex) when (ex is not ConfirmationRequiredException) { errors.Add(ex.Message); }
        }
        if (commit && errors.All(e => e is null)) await tx.CommitAsync(ct); // وگرنه تراکنش برمی‌گردد
        return errors;
    }

    private async Task<Asset> CreateCoreAsync(SaveAssetRequest r, CancellationToken ct)
    {
        if (r.Funding == AssetFunding.PurchaseInvoice) throw new DomainException("کارت دارایی خریداری‌شده از انبار را فاکتور خرید صادر می‌کند.");
        await uow.LockAsync("code:Asset", ct);
        var code = PersianText.NormalizeOrNull(r.Code) ?? (await LastCodeAsync(db, ct) + 1).ToString("00000");
        var asset = new Asset(code, user.UserId, Now);
        var (_, write) = await ApplyAsync(asset, r, null, ct);
        if (await db.Assets.AnyAsync(a => a.Code == asset.Code, ct)) throw new DomainException($"شماره پلاک {asset.Code} تکراری است.");
        db.Add(asset);
        await db.SaveChangesAsync(ct);
        var doc = await NewDocAsync(asset.Id, AssetDocKind.Acquire, ct);
        write(doc);
        db.Add(doc);
        await db.SaveChangesAsync(ct);
        await PostAsync(asset, doc, ct);
        return asset;
    }

    public async Task UpdateAsync(int id, SaveAssetRequest r, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Edit);
        await using var tx = await uow.BeginAsync(ct);
        var asset = await LoadAsync(id, ct);
        var docs = await DocsAsync(id, true, ct);
        var acquire = docs.Single(d => d.Kind == AssetDocKind.Acquire);
        if (asset.PurchaseInvoiceId is not null)
        {
            // بها و نوع از فاکتور، روش و محل از تحویل می‌آید؛ این‌جا فقط مشخصات توصیفی
            asset.Describe(string.IsNullOrWhiteSpace(r.Code) ? asset.Code : r.Code, r.Title, r.SerialNo, r.Notes);
            if (await db.Assets.AnyAsync(a => a.Id != id && a.Code == asset.Code, ct)) throw new DomainException($"شماره پلاک {asset.Code} تکراری است.");
            asset.Touch(Now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return;
        }
        var before = FinancialKey.Of(asset, acquire);
        var (after, write) = await ApplyAsync(asset, r, acquire, ct);
        if (await db.Assets.AnyAsync(a => a.Id != id && a.Code == asset.Code, ct)) throw new DomainException($"شماره پلاک {asset.Code} تکراری است.");
        if (before != after)
        {
            if (docs.Count > 1) throw new DomainException("این دارایی مخارج، جابه‌جایی یا خروج دارد؛ مشخصات مالی و محلش از این‌جا عوض نمی‌شود. اول آن رویدادها را حذف کنید.");
            if (await db.Runs.AnyAsync(x => x.Lines.Any(l => l.AssetId == id), ct))
                throw new DomainException("برای این دارایی استهلاک محاسبه شده است؛ مشخصات مالی و محلش از این‌جا عوض نمی‌شود. برای مرکز یا محل تازه «جابه‌جایی» ثبت کنید، یا اول محاسبه‌های استهلاک را از آخر حذف کنید.");
            var (oldType, wasCredit) = (acquire.PostingDocType, acquire.Funding == AssetFunding.Supplier);
            if (oldType is not null) await posting.EnsureChangeableAsync(AssetDoc.Module, oldType, acquire.Id, ct);
            write(acquire);
            await db.SaveChangesAsync(ct);
            if (oldType is not null && acquire.PostingDocType is null) await posting.UnpostAsync(AssetDoc.Module, oldType, acquire.Id, ct);
            else await PostAsync(asset, acquire, ct);
            if (acquire.Funding == AssetFunding.Supplier) await settlements.FitAsync(InvoiceKind.AssetPurchase, acquire.Id, ct);
            else if (wasCredit) await settlements.RemoveAsync(InvoiceKind.AssetPurchase, acquire.Id, ct);
        }
        asset.Touch(Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Delete);
        await using var tx = await uow.BeginAsync(ct);
        var asset = await LoadAsync(id, ct);
        var docs = await DocsAsync(id, true, ct);
        if (asset.PurchaseInvoiceId is not null) throw new DomainException("این کارت از فاکتور خرید صادر شده است و با اصلاح یا حذف همان فاکتور حذف می‌شود.");
        if (docs.Count > 1) throw new DomainException("این دارایی مخارج، جابه‌جایی یا خروج دارد؛ اول آن رویدادها را حذف کنید.");
        if (await db.Runs.AnyAsync(x => x.Lines.Any(l => l.AssetId == id), ct)) throw new DomainException("برای این دارایی استهلاک محاسبه شده و حذف نمی‌شود؛ اگر دیگر نیست «کنارگذاری» را ثبت کنید.");
        var acquire = docs[0];
        await RemoveDocAsync(acquire, ct);
        await db.SaveChangesAsync(ct); // رویداد پیش از خود دارایی
        db.Remove(asset);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>ثبت مخارج بعدی، جابه‌جایی، فروش یا کنارگذاری.</summary>
    public async Task<long> AddDocAsync(int assetId, SaveAssetDocRequest r, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Events);
        await using var tx = await uow.BeginAsync(ct);
        var asset = await LoadAsync(assetId, ct);
        var docs = await DocsAsync(assetId, false, ct);
        if (asset.Status == AssetStatus.InStock) throw new DomainException($"دارایی {asset.Code} هنوز در انبار است؛ اول «تحویل و بهره‌برداری» را بزنید.");
        if (asset.Status == AssetStatus.Out) throw new DomainException($"دارایی {asset.Code} از شرکت خارج شده است؛ رویداد تازه نمی‌گیرد.");
        var date = PersianDate.Parse(r.Date);
        if (date < docs.Single(d => d.Kind == AssetDocKind.Acquire).DocDate) throw new DomainException("تاریخ پیش از تاریخ تحصیل دارایی است.");
        if (r.PersonId is int personId) await PersonAsync(personId, ct);
        var doc = await NewDocAsync(assetId, r.Kind, ct);
        switch (r.Kind)
        {
            case AssetDocKind.Improve:
                doc.SetCost(date, r.Funding ?? throw new DomainException("روش تأمین مخارج را انتخاب کنید."), r.Amount, r.VatAmount, r.PersonId, r.InvoiceNo, r.AddedMonths, r.Description);
                break;
            case AssetDocKind.Move:
                if (date < docs.Where(d => d.Kind is AssetDocKind.Acquire or AssetDocKind.Move).Max(d => d.DocDate)) throw new DomainException("جابه‌جایی دیرتری برای این دارایی ثبت شده است؛ تاریخ باید بعد از آن باشد.");
                await CheckPlaceAsync(asset.Method, r.CenterId, r.LocationId, r.CustodianId, ct);
                if ((asset.CenterId, asset.LocationId, asset.CustodianId) == (r.CenterId, r.LocationId, r.CustodianId)) throw new DomainException("مرکز، محل و تحویل‌گیرنده همان قبلی است.");
                doc.SetPlace(date, r.CenterId, r.LocationId, r.CustodianId, r.Description);
                asset.Place(r.CenterId, r.LocationId, r.CustodianId);
                break;
            case AssetDocKind.Sale or AssetDocKind.Scrap:
                if (date < docs.Max(d => d.DocDate)) throw new DomainException("برای این دارایی رویداد دیرتری ثبت شده است؛ تاریخ خروج باید بعد از آن باشد.");
                var state = (await AssetBook.LoadAsync(db, [assetId], ct)).Single();
                if (state.LastMonth >= PersianMonth.Of(date))
                    throw new DomainException($"استهلاک این دارایی تا {AssetBook.MonthTitle(state.LastMonth!.Value)} محاسبه شده است؛ اول محاسبه‌های آن ماه و ماه‌های بعد از خروج را حذف کنید.");
                if (state.Compute(PersianMonth.Of(date) - 1).Amount > 0)
                    throw new DomainException($"اول استهلاک را تا {AssetBook.MonthTitle(PersianMonth.Of(date) - 1)} (ماه پیش از خروج) محاسبه کنید تا سود و زیان درست باشد.");
                doc.SetOut(date, r.Amount, r.VatAmount, r.PersonId, r.InvoiceNo, AssetBook.Cost(docs), state.Accumulated, r.Description);
                asset.SetStatus(AssetStatus.Out);
                break;
            default: throw new DomainException("نوع رویداد معتبر نیست.");
        }
        db.Add(doc);
        asset.Touch(Now);
        await db.SaveChangesAsync(ct);
        await PostAsync(asset, doc, ct);
        await tx.CommitAsync(ct);
        return doc.Id;
    }

    /// <summary>حذف رویداد (بجز تحصیل) و سندش؛ از آخرین به اولین.</summary>
    public async Task DeleteDocAsync(long docId, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Events);
        await using var tx = await uow.BeginAsync(ct);
        var assetId = await db.Docs.Where(d => d.Id == docId).Select(d => (int?)d.AssetId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("رویداد دارایی پیدا نشد.");
        var asset = await LoadAsync(assetId, ct);
        var docs = await DocsAsync(assetId, true, ct);
        var doc = docs.Single(d => d.Id == docId);
        if (doc.Kind == AssetDocKind.Acquire) throw new DomainException("تحصیل با حذف خود دارایی حذف می‌شود.");
        if (doc.Kind == AssetDocKind.Returned) throw new DomainException("این رویداد از «برگشت از خرید» آمده و با حذف همان برگشت حذف می‌شود.");
        if (!doc.IsOut && asset.Status == AssetStatus.Out) throw new DomainException("دارایی خارج شده است؛ اول فروش یا کنارگذاری آن را حذف کنید.");
        if (doc.IsOut) asset.SetStatus(AssetStatus.InUse);
        if (doc.Kind == AssetDocKind.Improve && (await AssetBook.LoadAsync(db, [assetId], ct)).Single().LastMonth >= AssetBook.EffectiveMonth(doc.DocDate))
            throw new DomainException("این مخارج در استهلاک محاسبه‌شده آمده است؛ اول آن محاسبه‌ها را حذف کنید.");
        if (doc.Kind == AssetDocKind.Move)
        {
            var places = docs.Where(d => d.Kind is AssetDocKind.Acquire or AssetDocKind.Move).OrderBy(d => d.DocDate).ThenBy(d => d.Id).ToList();
            if (places[^1] != doc) throw new DomainException("بعد از این، جابه‌جایی دیگری ثبت شده است؛ اول آن را حذف کنید.");
            asset.Place(places[^2].CenterId, places[^2].LocationId, places[^2].CustodianId);
        }
        await RemoveDocAsync(doc, ct);
        asset.Touch(Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------

    private async Task RemoveDocAsync(AssetDoc doc, CancellationToken ct)
    {
        if (doc.Funding == AssetFunding.Supplier) await settlements.RemoveAsync(InvoiceKind.AssetPurchase, doc.Id, ct);
        if (doc.Kind == AssetDocKind.Sale) await settlements.RemoveAsync(InvoiceKind.AssetSale, doc.Id, ct);
        if (doc.PostingDocType is { } type) await posting.UnpostAsync(AssetDoc.Module, type, doc.Id, ct);
        db.Remove(doc);
    }

    private async Task<AssetDoc> NewDocAsync(int assetId, AssetDocKind kind, CancellationToken ct)
    {
        await uow.LockAsync("no:AssetDoc", ct);
        return new AssetDoc(assetId, (await db.Docs.MaxAsync(d => (int?)d.DocNo, ct) ?? 0) + 1, kind, user.UserId, Now);
    }

    /// <summary>بزرگ‌ترین پلاک عددی؛ پلاک خودکار بعدی یکی بیشتر است.</summary>
    internal static async Task<int> LastCodeAsync(IAssetsDbContext db, CancellationToken ct) =>
        (await db.Assets.Select(a => a.Code).ToListAsync(ct)).Select(c => int.TryParse(c, out var n) ? n : 0).DefaultIfEmpty(0).Max();

    /// <summary>همه چیزهایی که به سند تحصیل، استهلاک یا محل کار دارد؛ بعد از استهلاک یا رویداد عوض نمی‌شود.</summary>
    private sealed record FinancialKey(int GroupId, DepreciationMethod Method, int? Life, decimal? Rate, decimal Salvage, DateOnly? Service, DateOnly? Opening, decimal OpeningAccumulated,
        DateOnly AcquiredOn, AssetFunding? Funding, decimal Cost, decimal Vat, int? Supplier, string? InvoiceNo, int? Center, int? Location, int? Custodian)
    {
        public static FinancialKey Of(Asset a, AssetDoc d) => new(a.GroupId, a.Method, a.LifeMonths, a.AnnualRate, a.SalvageValue, a.ServiceDate, a.OpeningDate, a.OpeningAccumulated,
            d.DocDate, d.Funding, d.Amount, d.VatAmount, d.PersonId, d.InvoiceNo, a.CenterId, a.LocationId, a.CustodianId);
    }

    /// <summary>کنترل و نوشتن مشخصات روی دارایی؛ خروجی: کلید مشخصات مالی تازه و کاری که رویداد تحصیل و محل را می‌نویسد.</summary>
    private async Task<(FinancialKey Key, Action<AssetDoc> Write)> ApplyAsync(Asset asset, SaveAssetRequest r, AssetDoc? current, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == r.GroupId, ct) ?? throw new DomainException("نوع دارایی انتخاب نشده یا پیدا نشد.");
        if (!group.IsActive && group.Id != asset.GroupId) throw new DomainException($"نوع «{group.Title}» غیرفعال است.");
        if (r.Method != DepreciationMethod.None && group.AccumulatedAccountId is null) throw new DomainException($"نوع «{group.Title}» استهلاک ندارد؛ روش را «بدون استهلاک» بگذارید.");
        if (r.Funding == AssetFunding.Opening && string.IsNullOrWhiteSpace(r.OpeningDate)) throw new DomainException("تاریخ اول دوره الزامی است.");
        var acquired = PersianDate.Parse(r.AcquiredOn);
        DateOnly? service = string.IsNullOrWhiteSpace(r.ServiceDate) ? null : PersianDate.Parse(r.ServiceDate);
        DateOnly? opening = r.Funding == AssetFunding.Opening ? PersianDate.Parse(r.OpeningDate!) : null;
        var acquiredYear = (short)PersianDate.PersianYear(acquired);
        if (r.Method == DepreciationMethod.Immediate && group.Method != DepreciationMethod.Immediate && r.Funding != AssetFunding.Opening
            && (asset.Method != r.Method || current?.Amount != r.Cost)
            && await db.Limits.AsNoTracking().FirstOrDefaultAsync(l => l.PersianYear == acquiredYear, ct) is { } limit && r.Cost >= limit.Limit)
            confirmations.Demand("asset-small-limit", $"بهای «{r.Title}» ({r.Cost:#,0} ریال) از حد نصاب سال {limit.PersianYear} ({limit.Limit:#,0} ریال) کمتر نیست و هزینه یک‌جای آن ممکن است از نظر مالیاتی پذیرفته نشود. با همین روش ثبت شود؟");
        if (r.SupplierId is int supplier) await PersonAsync(supplier, ct, current?.PersonId);
        await CheckPlaceAsync(r.Method, r.CenterId, r.LocationId, r.CustodianId, ct, asset);

        asset.Describe(string.IsNullOrWhiteSpace(r.Code) ? asset.Code : r.Code, r.Title, r.SerialNo, r.Notes);
        asset.SetFinancials(group.Id, r.Method, r.LifeMonths, r.AnnualRate, r.SalvageValue, acquired, service, opening, r.Funding == AssetFunding.Opening ? r.OpeningAccumulated : 0, r.Cost);
        var key = new FinancialKey(asset.GroupId, asset.Method, asset.LifeMonths, asset.AnnualRate, asset.SalvageValue, asset.ServiceDate, asset.OpeningDate, asset.OpeningAccumulated,
            acquired, r.Funding, r.Cost, r.VatAmount, r.SupplierId, PersianText.NormalizeOrNull(r.InvoiceNo), r.CenterId, r.LocationId, r.CustodianId);
        return (key, doc =>
        {
            doc.SetCost(acquired, r.Funding, r.Cost, r.VatAmount, r.SupplierId, r.InvoiceNo, null, null);
            doc.SetPlace(acquired, r.CenterId, r.LocationId, r.CustodianId, null);
            asset.Place(r.CenterId, r.LocationId, r.CustodianId);
        });
    }

    private async Task CheckPlaceAsync(DepreciationMethod method, int? centerId, int? locationId, int? custodianId, CancellationToken ct, Asset? current = null)
    {
        if (method != DepreciationMethod.None && centerId is null) throw new DomainException("مرکز هزینه دارایی استهلاک‌پذیر الزامی است.");
        if (centerId is int c)
        {
            var center = await db.Centers.FirstOrDefaultAsync(x => x.Id == c, ct) ?? throw new DomainException("مرکز هزینه پیدا نشد.");
            if (!center.IsActive && c != current?.CenterId) throw new DomainException($"مرکز هزینه «{center.Title}» غیرفعال است.");
        }
        if (locationId is int l && !await db.Locations.AnyAsync(x => x.Id == l, ct)) throw new DomainException("محل استقرار پیدا نشد.");
        if (custodianId is int p) await PersonAsync(p, ct, current?.CustodianId);
    }

    private async Task PersonAsync(int id, CancellationToken ct, int? current = null)
    {
        var person = await db.Persons.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new DomainException("شخص انتخاب‌شده پیدا نشد.");
        if (!person.IsActive && id != current) throw new DomainException($"شخص «{person.DisplayName}» غیرفعال است.");
    }

    private async Task PostAsync(Asset asset, AssetDoc doc, CancellationToken ct)
    {
        if (doc.PostingDocType is not { } type) return;
        var group = await db.Groups.AsNoTracking().FirstAsync(g => g.Id == asset.GroupId, ct);
        IReadOnlyList<PostingDetail> person = doc.PersonId is int p ? [new PostingDetail(PostingDetailKind.Person, p)] : [];
        var name = $"{asset.Code} - {asset.Title}";
        List<PostingLine> lines;
        string description;
        if (doc.IsOut)
        {
            description = $"{(doc.Kind == AssetDocKind.Sale ? "فروش" : "کنارگذاری")} دارایی {name}";
            lines =
            [
                new("accumulated", doc.OutAccumulated!.Value, [], $"استهلاک انباشته {name}", AccountId: group.AccumulatedAccountId ?? group.AssetAccountId),
                new("receivable", doc.Total, person, description),
                new("asset", doc.OutCost!.Value, [], $"بهای {name}", AccountId: group.AssetAccountId),
                new("vat", doc.VatAmount, [], $"ارزش افزوده {description}"),
                // زیان = مبلغ منفی در طرف بستانکار، یعنی بدهکار همین معین
                new(group.IsIntangible ? "gain_intangible" : "gain", doc.Gain, [], $"{(doc.Gain >= 0 ? "سود" : "زیان")} {description}"),
            ];
        }
        else
        {
            description = $"{(doc.Kind == AssetDocKind.Acquire ? "تحصیل" : "مخارج")} دارایی {name}{(doc.InvoiceNo is { } no ? $" - فاکتور {no}" : "")}";
            lines =
            [
                new("asset", doc.Amount, [], description, AccountId: group.AssetAccountId),
                new("vat", doc.VatAmount, [], $"ارزش افزوده {description}"),
                doc.Funding == AssetFunding.Supplier ? new("payable", doc.Total, person, description) : new("in_progress", doc.Total, [], description),
            ];
        }
        await posting.PostAsync(new PostingRequest(AssetDoc.Module, type, doc.Id, doc.DocDate, description.Length > 500 ? description[..500] : description, lines.Where(l => l.Amount != 0).ToList()), ct);
    }

    private async Task<Asset> LoadAsync(int id, CancellationToken ct) =>
        await db.Assets.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException($"دارایی با شناسه {id} پیدا نشد.");

    private async Task<List<AssetDoc>> DocsAsync(int assetId, bool tracking, CancellationToken ct)
    {
        var query = db.Docs.Where(d => d.AssetId == assetId);
        return await (tracking ? query : query.AsNoTracking()).OrderBy(d => d.DocDate).ThenBy(d => d.Id).ToListAsync(ct);
    }
}
