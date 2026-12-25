using Erp.Accounting.Contracts;
using Erp.Assets.Contracts;
using Erp.Inventory.Contracts;
using Erp.Purchases.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Erp.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Erp.Purchases.Application;

public sealed record ImportLineRequest(int ItemId, decimal Quantity, decimal UnitPrice, decimal? Weight = null, string? Description = null);

/// <param name="InvoiceDate">تاریخ فاکتور خارجی؛ با نرخ می‌آید و سند کالای در راه را صادر می‌کند. خالی = هنوز فاکتور نشده.</param>
public sealed record SaveImportFileRequest(string Date, int SupplierId, short CurrencyId, long? OrderId, string? RegistrationNo, string? Incoterm, string? InvoiceNo, string? InvoiceDate, decimal? ExchangeRate, string? Description, List<ImportLineRequest> Lines);

public sealed record SaveImportCostRequest(string Date, short TypeId, int SupplierId, PayableKind PayableKind, string? InvoiceNo, short? CurrencyId, decimal? CurrencyAmount, decimal? ExchangeRate, decimal Amount, decimal VatAmount, AllocationBasis Basis, string? Description);

public enum ImportStage : byte { Open = 0, Invoiced = 1, Received = 2 }

public sealed record ImportListItemDto(long Id, int DocNo, string Date, string SupplierName, string Currency, decimal Amount, decimal Rials, decimal Costs, ImportStage Stage, bool Outdated, string? RegistrationNo, string? InvoiceNo, string? Description);

/// <param name="Landed">بهای تمام‌شده ریالی ردیف با سهم هزینه‌ها؛ تا فاکتور خارجی نیامده خالی است.</param>
public sealed record ImportLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, decimal UnitPrice, decimal Amount, decimal? Weight, string? Description, decimal? Landed);

public sealed record ImportCostDto(long Id, int DocNo, string Date, short TypeId, string TypeTitle, int SupplierId, string SupplierName, PayableKind PayableKind, string? InvoiceNo, short? CurrencyId, decimal? CurrencyAmount, decimal? ExchangeRate,
    decimal Amount, decimal VatAmount, AllocationBasis Basis, string? Description, PurchaseVoucherDto? Voucher);

/// <param name="Outdated">بعد از ورود به انبار هزینه‌ای عوض شده و بهای کالا باید دوباره محاسبه شود.</param>
/// <param name="LandedError">علتی که بهای ردیف‌ها حساب نشده (مثلاً وزن خالی).</param>
public sealed record ImportFileDto(long Id, int DocNo, string Date, int SupplierId, string SupplierName, short CurrencyId, string Currency, long? OrderId, int? OrderNo, string? RegistrationNo, string? Incoterm, string? InvoiceNo, string? InvoiceDate, decimal? ExchangeRate,
    decimal Amount, decimal Rials, decimal CostTotal, string? Description, ImportStage Stage, bool Outdated, string? LandedError, List<ImportLineDto> Lines, List<ImportCostDto> Costs, PurchaseVoucherDto? Voucher, PurchaseDocDto? PurchaseInvoice, string? FinalDate, List<long> ReceiptLineIds);

/// <summary>ردیف رسید همین فروشنده که کالایش در پرونده هست و هنوز فاکتور نشده (یا در همین پرونده آمده).</summary>
public sealed record ImportReceiptDto(long LineId, long DocId, int DocNo, string Date, string Warehouse, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, decimal Quantity, bool Selected);

/// <param name="PaidAmount">ارزی که پیش از فاکتور به فروشنده پرداخت شده.</param>
/// <param name="Suggested">نرخ آمیخته: بخش پرداخت‌شده با نرخ پرداخت، باقی با نرخ روز.</param>
public sealed record ImportRateDto(decimal PaidAmount, decimal? PaidRate, decimal? DayRate, decimal? Suggested);

/// <summary>خرید خارجی: فاکتور ارزی، هزینه‌ها و بردن همه به بهای کالای رسیده.</summary>
public class ImportFileService(IPurchasesDbContext db, IVoucherPosting posting, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IImportDetailLinks links, ICurrencies currencies, IAssetCards cards,
    IInvoiceSettlements settlements, IProcessGate gate)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <param name="openOnly">فقط پرونده‌هایی که کالایشان هنوز وارد انبار نشده.</param>
    public async Task<List<ImportListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, bool openOnly, CancellationToken ct, int? latest = null)
    {
        access.Demand(PurchasePermissions.ImportView);
        var query = db.ImportFiles.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(f => f.CreatedBy == access.UserId);
        if (!string.IsNullOrWhiteSpace(fromDate)) { var f = PersianDate.Parse(fromDate); query = query.Where(x => x.DocDate >= f); }
        if (!string.IsNullOrWhiteSpace(toDate)) { var t = PersianDate.Parse(toDate); query = query.Where(x => x.DocDate <= t); }
        if (openOnly) query = query.Where(x => !db.PurchaseInvoices.Any(i => i.ImportFileId == x.Id));
        var rows = await query.OrderByDescending(f => f.DocDate).ThenByDescending(f => f.DocNo).Take(latest ?? int.MaxValue).Select(f => new
        {
            f.Id, f.DocNo, f.DocDate, f.CurrencyId, f.Amount, f.ExchangeRate, f.RegistrationNo, f.InvoiceNo, f.Description, f.InvoiceDate,
            Supplier = db.Parties.Where(p => p.Id == f.SupplierId).Select(p => p.DisplayName).FirstOrDefault(),
            Costs = db.ImportCosts.Where(c => c.FileId == f.Id).Sum(c => (decimal?)c.Amount) ?? 0,
            Final = db.PurchaseInvoices.Where(i => i.ImportFileId == f.Id).Select(i => (decimal?)(i.GrossAmount - i.DiscountAmount)).FirstOrDefault(),
        }).ToListAsync(ct);
        var names = (await currencies.ListAsync(ct)).ToDictionary(c => c.Id, c => c.Title);
        term = PersianText.NormalizeOrNull(term);
        return rows.Select(r =>
        {
            var rials = r.ExchangeRate is { } rate ? TradeMath.Rial(r.Amount * rate) : 0;
            return new ImportListItemDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.Supplier ?? "?", names.GetValueOrDefault(r.CurrencyId, "?"), r.Amount, rials, r.Costs,
                r.Final is not null ? ImportStage.Received : r.InvoiceDate is not null ? ImportStage.Invoiced : ImportStage.Open, r.Final is { } final && final != rials + r.Costs, r.RegistrationNo, r.InvoiceNo, r.Description);
        }).Where(r => term is null || r.SupplierName.Contains(term) || (r.RegistrationNo ?? "").Contains(term) || (r.InvoiceNo ?? "").Contains(term) || (r.Description ?? "").Contains(term) || r.DocNo.ToString() == term).ToList();
    }

    public async Task<ImportFileDto> GetAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportView);
        var f = await LoadAsync(id, false, ct);
        var itemIds = f.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var costs = await db.ImportCosts.AsNoTracking().Where(c => c.FileId == id).OrderBy(c => c.DocNo).ToListAsync(ct);
        var types = await db.ImportCostTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Title, ct);
        var partyIds = costs.Select(c => c.SupplierId).Append(f.SupplierId).Distinct().ToList();
        var parties = await db.Parties.Where(p => partyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var vouchers = await posting.FindAsync(PurchaseInvoice.Module, ImportCost.DocType, costs.Select(c => c.Id).ToList(), ct);
        var own = await posting.FindAsync(PurchaseInvoice.Module, ImportFile.DocType, [id], ct);
        var invoice = await db.PurchaseInvoices.Include(i => i.Lines).AsNoTracking().FirstOrDefaultAsync(i => i.ImportFileId == id, ct);

        var lines = f.Lines.OrderBy(l => l.RowNo).ToList();
        decimal[]? landed = null;
        string? error = null;
        if (f.IsInvoiced)
            try { landed = Landed(f, costs, types); }
            catch (DomainException ex) { error = ex.Message; }
        var total = f.Rials + costs.Sum(c => c.Amount);
        return new ImportFileDto(f.Id, f.DocNo, PersianDate.ToPersian(f.DocDate), f.SupplierId, parties.GetValueOrDefault(f.SupplierId, "?"), f.CurrencyId, (await currencies.DemandAsync(f.CurrencyId, true, ct)).Title, f.OrderId,
            f.OrderId is long o ? await db.Orders.Where(x => x.Id == o).Select(x => (int?)x.DocNo).FirstOrDefaultAsync(ct) : null, f.RegistrationNo, f.Incoterm, f.InvoiceNo, f.InvoiceDate is { } d ? PersianDate.ToPersian(d) : null, f.ExchangeRate,
            f.Amount, f.Rials, costs.Sum(c => c.Amount), f.Description, invoice is not null ? ImportStage.Received : f.IsInvoiced ? ImportStage.Invoiced : ImportStage.Open, invoice is not null && invoice.NetAmount != total, error,
            lines.Select((l, i) =>
            {
                var item = items.GetValueOrDefault(l.ItemId);
                return new ImportLineDto(l.Id, l.RowNo, l.ItemId, item?.Code ?? "?", item?.Title ?? "?", item?.UnitTitle ?? "", l.Quantity, l.UnitPrice, l.Amount, l.Weight, l.Description, landed?[i]);
            }).ToList(),
            costs.Select(c => new ImportCostDto(c.Id, c.DocNo, PersianDate.ToPersian(c.DocDate), c.TypeId, types.GetValueOrDefault(c.TypeId, "?"), c.SupplierId, parties.GetValueOrDefault(c.SupplierId, "?"), c.PayableKind, c.InvoiceNo, c.CurrencyId, c.CurrencyAmount, c.ExchangeRate,
                c.Amount, c.VatAmount, c.Basis, c.Description, PurchaseVoucherDto.Of(vouchers.GetValueOrDefault(c.Id)))).ToList(),
            PurchaseVoucherDto.Of(own.GetValueOrDefault(id)), invoice is null ? null : new PurchaseDocDto(invoice.Id, invoice.DocNo, PersianDate.ToPersian(invoice.DocDate)), invoice is null ? null : PersianDate.ToPersian(invoice.DocDate),
            invoice?.Lines.Select(l => l.ReceiptLineId!.Value).ToList() ?? []);
    }

    public async Task<long> CreateAsync(SaveImportFileRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:ImportFile", ct);
        var file = new ImportFile((await db.ImportFiles.MaxAsync(f => (int?)f.DocNo, ct) ?? 0) + 1, user.UserId, Now);
        await ApplyAsync(file, r, ct);
        db.Add(file);
        await db.SaveChangesAsync(ct);
        await PostAsync(file, ct);
        await tx.CommitAsync(ct);
        return file.Id;
    }

    public async Task UpdateAsync(long id, SaveImportFileRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        await posting.EnsureChangeableAsync(PurchaseInvoice.Module, ImportFile.DocType, id, ct);
        await using var tx = await uow.BeginAsync(ct);
        var file = await LoadAsync(id, true, ct);
        await EnsureNotReceivedAsync(file, "اصلاح", ct);
        var previous = file.Lines.Select(l => l.ItemId).ToHashSet();
        file.ClearLines();
        await db.SaveChangesAsync(ct);
        await ApplyAsync(file, r, ct, previous);
        file.Touch(Now);
        await db.SaveChangesAsync(ct);
        await PostAsync(file, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportDelete);
        await using var tx = await uow.BeginAsync(ct);
        var file = await LoadAsync(id, true, ct);
        await EnsureNotReceivedAsync(file, "حذف", ct);
        if (await db.ImportCosts.AnyAsync(c => c.FileId == id, ct)) throw new DomainException($"پرونده {file.DocNo:000000} هزینه دارد؛ اول هزینه‌هایش را حذف کنید.");
        await posting.UnpostAsync(PurchaseInvoice.Module, ImportFile.DocType, id, ct);
        await links.DeleteAsync(id, ct);
        db.Remove(file);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>نرخ پیشنهادی فاکتور: اگر ارز پیش از فاکتور پرداخت شده، همان نرخ پرداخت است (پیش‌پرداخت تسعیر نمی‌شود) و برای باقی نرخ روز.</summary>
    public async Task<ImportRateDto> SuggestRateAsync(long? id, int supplierId, short currencyId, decimal amount, string date, CancellationToken ct)
    {
        access.DemandAny(PurchasePermissions.ImportCreate, PurchasePermissions.ImportEdit);
        var day = PersianDate.Parse(date);
        var rate = await currencies.RateAsync(currencyId, day, ct);
        var account = await AccountOfAsync(ImportFile.DocType, "payable", ct);
        var balance = await currencies.PersonBalanceAsync(supplierId, account, currencyId, day, ct);
        var (paid, rials) = (balance.Amount, balance.Rials);
        if (id is long existing && await db.ImportFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == existing && f.SupplierId == supplierId && f.CurrencyId == currencyId && f.InvoiceDate <= day, ct) is { } own)
            (paid, rials) = (paid + own.Amount, rials + own.Rials); // بدهی خود همین فاکتور کنار گذاشته شود
        if (paid <= 0) return new ImportRateDto(0, null, rate, rate);
        var paidRate = Math.Round(rials / paid, 6);
        var rest = Math.Max(amount - paid, 0);
        return new ImportRateDto(paid, paidRate, rate, rest == 0 || amount <= 0 ? paidRate : rate is { } r ? Math.Round(((amount - rest) * paidRate + rest * r) / amount, 6) : null);
    }

    // ---------- هزینه‌ها ----------

    public async Task<long> SaveCostAsync(long fileId, long? id, SaveImportCostRequest r, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        if (id is long check) await posting.EnsureChangeableAsync(PurchaseInvoice.Module, ImportCost.DocType, check, ct);
        await using var tx = await uow.BeginAsync(ct);
        var file = await LoadAsync(fileId, false, ct);
        ImportCost cost;
        if (id is long existing) cost = await db.ImportCosts.FirstOrDefaultAsync(c => c.Id == existing && c.FileId == fileId, ct) ?? throw new NotFoundException("هزینه پیدا نشد.");
        else
        {
            await uow.LockAsync("no:ImportCost", ct);
            cost = new ImportCost((await db.ImportCosts.MaxAsync(c => (int?)c.DocNo, ct) ?? 0) + 1, fileId, user.UserId, Now);
            db.Add(cost);
        }
        var type = await db.ImportCostTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == r.TypeId, ct) ?? throw new DomainException("نوع هزینه را انتخاب کنید.");
        if (!type.IsActive && cost.TypeId != type.Id) throw new DomainException($"نوع هزینه «{type.Title}» غیرفعال است.");
        var party = await db.Parties.FirstOrDefaultAsync(p => p.Id == r.SupplierId, ct) ?? throw new DomainException("طرف حساب هزینه (گمرک، بیمه، شرکت حمل، ...) را انتخاب کنید.");
        if (!party.IsActive && party.Id != cost.SupplierId) throw new DomainException($"شخص «{party.DisplayName}» غیرفعال است.");
        if (r.CurrencyId is short currency) await currencies.DemandAsync(currency, currency == cost.CurrencyId, ct);
        cost.Set(new ImportCostInput(PersianDate.Parse(r.Date), type.Id, party.Id, r.PayableKind, r.InvoiceNo, r.CurrencyId, r.CurrencyAmount, r.ExchangeRate, r.Amount, r.VatAmount, r.Basis, r.Description), id is null ? null : Now);
        await db.SaveChangesAsync(ct);

        PostingDetail[] detail = [new(PostingDetailKind.ImportFile, fileId)];
        var name = $"{type.Title} پرونده خارجی {file.DocNo:000000}";
        var fx = cost.CurrencyId is short c1 ? new PostingCurrency(c1, cost.CurrencyAmount!.Value, cost.ExchangeRate!.Value) : null;
        await posting.PostAsync(new PostingRequest(PurchaseInvoice.Module, ImportCost.DocType, cost.Id, cost.DocDate, PurchaseInvoiceService.Cut($"{name} - {party.DisplayName}" + (cost.Description is { } d ? $" - {d}" : "")),
        [
            new PostingLine("cost", cost.Amount, detail, name, AccountId: type.AccountId), // دارایی غیرپولی است؛ فقط بدهی ارزی می‌ماند
            new PostingLine("vat", cost.VatAmount, [], $"ارزش افزوده {name}"),
            new PostingLine(cost.PayableKind == PayableKind.Trade ? "payable_trade" : "payable_other", cost.Amount + cost.VatAmount, [new PostingDetail(PostingDetailKind.Person, party.Id)], cost.InvoiceNo is { } no ? $"{name}، سند {no}" : name, Currency: fx),
        ]), ct);
        if (cost.CurrencyId is null) await settlements.FitAsync(InvoiceKind.ImportCost, cost.Id, ct);
        else await settlements.RemoveAsync(InvoiceKind.ImportCost, cost.Id, ct); // بدهی ارزی با مانده ارزی دنبال می‌شود
        await tx.CommitAsync(ct);
        return cost.Id;
    }

    public async Task DeleteCostAsync(long fileId, long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        await using var tx = await uow.BeginAsync(ct);
        await LoadAsync(fileId, false, ct);
        var cost = await db.ImportCosts.FirstOrDefaultAsync(c => c.Id == id && c.FileId == fileId, ct) ?? throw new NotFoundException("هزینه پیدا نشد.");
        await settlements.RemoveAsync(InvoiceKind.ImportCost, id, ct);
        await posting.UnpostAsync(PurchaseInvoice.Module, ImportCost.DocType, id, ct);
        db.Remove(cost);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>پرونده یک هزینه (پل از سند یا فاکتور باز خزانه‌داری).</summary>
    public async Task<long> FileOfCostAsync(long costId, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportView);
        return await db.ImportCosts.Where(c => c.Id == costId).Select(c => (long?)c.FileId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("هزینه پیدا نشد.");
    }

    // ---------- ورود به انبار ----------

    /// <summary>رسیدهای خرید همین فروشنده برای کالاهای پرونده که هنوز فاکتور نشده‌اند، و ردیف‌هایی که همین پرونده برداشته است.</summary>
    public async Task<List<ImportReceiptDto>> ReceiptsAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportView);
        var file = await LoadAsync(id, false, ct);
        var itemIds = file.Lines.Select(l => l.ItemId).Distinct().ToList();
        var invoiced = db.PurchaseInvoices.Where(i => i.ImportFileId == null || i.ImportFileId != id).SelectMany(i => i.Lines).Where(l => l.ReceiptLineId != null).Select(l => l.ReceiptLineId!.Value);
        var mine = (await db.PurchaseInvoices.Where(i => i.ImportFileId == id).SelectMany(i => i.Lines).Select(l => l.ReceiptLineId!.Value).ToListAsync(ct)).ToHashSet();
        var lines = await db.StockLines.Where(s => s.DocType == StockDocType.PurchaseReceipt && s.PartyId == file.SupplierId && itemIds.Contains(s.ItemId) && !invoiced.Contains(s.Id)).OrderBy(s => s.DocDate).ThenBy(s => s.DocNo).ThenBy(s => s.RowNo).ToListAsync(ct);
        var items = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        return lines.Select(s => new ImportReceiptDto(s.Id, s.DocId, s.DocNo, PersianDate.ToPersian(s.DocDate), s.WarehouseTitle, s.RowNo, s.ItemId, items[s.ItemId].Code, items[s.ItemId].Title, items[s.ItemId].UnitTitle, s.Quantity, mine.Contains(s.Id))).ToList();
    }

    /// <summary>
    /// بهای فاکتور خارجی و همه هزینه‌ها را به رسیدهای انتخاب‌شده می‌برد: یک فاکتور خرید با بهای تمام‌شده که بستانکارش معین‌های پرونده است.
    /// اجرای دوباره (هزینه‌ای که دیرتر رسیده) همان فاکتور را با بهای تازه بازنویسی می‌کند. مقدار رسید می‌تواند با فاکتور خارجی فرق کند؛ بهای کالا روی مقدار رسیده می‌نشیند.
    /// </summary>
    public async Task<long> ReceiveAsync(long id, string date, List<long> receiptLineIds, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        await using var tx = await uow.BeginAsync(ct);
        var file = await LoadAsync(id, false, ct);
        if (!file.IsInvoiced) throw new DomainException("اول تاریخ و نرخ فاکتور خارجی را ثبت کنید.");
        await gate.DemandApprovedAsync("ImportFile", id, ct);
        var invoice = await db.PurchaseInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.ImportFileId == id, ct);
        if (invoice is not null) await posting.EnsureChangeableAsync(PurchaseInvoice.Module, PurchaseInvoice.DocType, invoice.Id, ct);

        var ids = receiptLineIds.Distinct().ToList();
        if (ids.Count == 0) throw new DomainException("ردیف‌های رسید این محموله را انتخاب کنید.");
        var receipts = await db.StockLines.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
        var fileItems = file.Lines.Select(l => l.ItemId).ToHashSet();
        if (receipts.Count != ids.Count || receipts.Any(s => s.DocType != StockDocType.PurchaseReceipt || s.PartyId != file.SupplierId || !fileItems.Contains(s.ItemId)))
            throw new DomainException("ردیف‌های انتخاب‌شده باید رسید خرید همین فروشنده و از کالاهای همین پرونده باشند؛ صفحه را تازه کنید.");
        var taken = await db.PurchaseInvoices.Where(i => i.ImportFileId == null || i.ImportFileId != id).SelectMany(i => i.Lines.Select(l => new { l.ReceiptLineId, i.DocNo })).Where(x => x.ReceiptLineId != null && ids.Contains(x.ReceiptLineId.Value)).FirstOrDefaultAsync(ct);
        if (taken is not null) throw new DomainException($"یکی از ردیف‌های رسید در فاکتور خرید {taken.DocNo:000000} آمده است.");
        var itemIds = fileItems.ToList();
        var items = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        if (fileItems.FirstOrDefault(i => receipts.All(s => s.ItemId != i)) is > 0 and var missing) throw new DomainException($"برای «{items[missing].Title}» رسیدی انتخاب نشده است؛ بهایش جایی برای رفتن ندارد.");

        var costs = await db.ImportCosts.AsNoTracking().Where(c => c.FileId == id).OrderBy(c => c.DocNo).ToListAsync(ct);
        var types = await db.ImportCostTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, ct);
        var landed = Landed(file, costs, types.ToDictionary(t => t.Key, t => t.Value.Title));
        var byItem = file.Lines.OrderBy(l => l.RowNo).Select((l, i) => (l.ItemId, Cost: landed[i])).GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.Sum(x => x.Cost));
        var lines = receipts.GroupBy(s => s.ItemId).SelectMany(g =>
        {
            var rows = g.OrderBy(s => s.DocDate).ThenBy(s => s.DocNo).ThenBy(s => s.RowNo).ToList();
            var shares = LandedCost.Split(byItem[g.Key], rows.Select(s => s.Quantity).ToList());
            return rows.Select((s, i) => new ImportedLineInput(s.ItemId, s.Quantity, shares[i], s.Id));
        }).ToList();

        var day = PersianDate.Parse(date);
        if (invoice is null)
        {
            await uow.LockAsync("no:PurchaseInvoice", ct);
            invoice = new PurchaseInvoice((await db.PurchaseInvoices.MaxAsync(i => (int?)i.DocNo, ct) ?? 0) + 1, user.UserId, Now);
            db.Add(invoice);
        }
        else
        {
            invoice.ClearLines();
            await db.SaveChangesAsync(ct);
            invoice.Touch(Now);
        }
        // یک فاکتور خارجی ممکن است در دو محموله (دو پرونده) برسد؛ شماره فاکتور در خریدهای هر فروشنده یکتاست
        var invoiceNo = file.InvoiceNo is { } number && !await db.PurchaseInvoices.AnyAsync(i => i.Id != invoice.Id && i.SupplierId == file.SupplierId && i.InvoiceNo == number, ct) ? number : null;
        invoice.SetHeader(day, file.SupplierId, PayableKind.Trade, invoiceNo, file.InvoiceDate <= day ? file.InvoiceDate : null, null, $"خرید خارجی، پرونده {file.DocNo:000000}");
        invoice.SetImport(file.Id, lines);
        await db.SaveChangesAsync(ct);

        PostingDetail[] detail = [new(PostingDetailKind.ImportFile, id)];
        var text = $"بهای کالای پرونده خارجی {file.DocNo:000000}";
        var posts = invoice.Lines.GroupBy(l => items[l.ItemId].PurchaseAccountId ?? throw new DomainException($"«{items[l.ItemId].Title}» معین موجودی ندارد.")).Select(g => new PostingLine("inventory", g.Sum(l => l.Amount), [], text, AccountId: g.Key)).ToList();
        posts.Add(new PostingLine("import", file.Rials, detail, "کالای در راه", AccountId: await AccountOfAsync(ImportFile.DocType, "goods", ct)));
        posts.AddRange(costs.GroupBy(c => types[c.TypeId].AccountId).Select(g => new PostingLine("import", g.Sum(c => c.Amount), detail, string.Join("، ", g.Select(c => types[c.TypeId].Title).Distinct()), AccountId: g.Key)));
        await posting.PostAsync(new PostingRequest(PurchaseInvoice.Module, PurchaseInvoice.DocType, invoice.Id, invoice.DocDate, $"ورود کالای پرونده خارجی {file.DocNo:000000} (فاکتور خرید {invoice.DocNo:000000})", posts), ct);
        await cards.SyncInvoiceAsync(PurchaseInvoiceService.Assets(invoice, items), ct);
        await tx.CommitAsync(ct);
        return invoice.Id;
    }

    /// <summary>برگشت ورود به انبار: فاکتور خرید و سندش حذف می‌شود و بها به معین‌های پرونده برمی‌گردد.</summary>
    public async Task UndoReceiveAsync(long id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        await using var tx = await uow.BeginAsync(ct);
        await LoadAsync(id, false, ct);
        var invoice = await db.PurchaseInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.ImportFileId == id, ct) ?? throw new DomainException("کالای این پرونده هنوز وارد انبار نشده است.");
        await cards.RemoveInvoiceAsync(invoice.Id, ct);
        await posting.UnpostAsync(PurchaseInvoice.Module, PurchaseInvoice.DocType, invoice.Id, ct);
        db.Remove(invoice);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------

    private static decimal[] Landed(ImportFile f, List<ImportCost> costs, Dictionary<short, string> types) =>
        LandedCost.Lines(f.Lines.OrderBy(l => l.RowNo).Select(l => (l.Quantity, l.Amount, l.Weight)).ToList(), f.Rials, costs.Select(c => (c.Amount, c.Basis, types.GetValueOrDefault(c.TypeId, "?"))));

    private async Task<int> AccountOfAsync(string docType, string key, CancellationToken ct) =>
        await db.TemplateAccounts.Where(t => t.DocType == docType && t.LineKey == key).Select(t => t.AccountId).FirstOrDefaultAsync(ct) ?? throw new DomainException("معین الگوی سند «فاکتور خرید خارجی» تعیین نشده است.");

    private async Task ApplyAsync(ImportFile file, SaveImportFileRequest r, CancellationToken ct, HashSet<int>? previous = null)
    {
        var supplier = await db.Parties.FirstOrDefaultAsync(p => p.Id == r.SupplierId, ct) ?? throw new DomainException("فروشنده انتخاب نشده یا پیدا نشد.");
        if (!supplier.IsActive && supplier.Id != file.SupplierId) throw new DomainException($"شخص «{supplier.DisplayName}» غیرفعال است.");
        await currencies.DemandAsync(r.CurrencyId, r.CurrencyId == file.CurrencyId, ct);
        await PurchaseItems.CheckAsync(db, r.Lines.Select(l => (l.ItemId, l.Quantity)).ToList(), previous ?? [], ct);
        if (r.OrderId is long order && order != file.OrderId)
        {
            if (await db.Orders.Where(o => o.Id == order).Select(o => (int?)o.SupplierId).FirstOrDefaultAsync(ct) != supplier.Id) throw new DomainException("سفارش خرید مال این فروشنده نیست.");
            await gate.DemandApprovedAsync("PurchaseOrder", order, ct);
        }
        file.SetHeader(PersianDate.Parse(r.Date), supplier.Id, r.CurrencyId, r.OrderId, r.RegistrationNo, r.Incoterm, r.InvoiceNo, string.IsNullOrWhiteSpace(r.InvoiceDate) ? null : PersianDate.Parse(r.InvoiceDate), r.ExchangeRate, r.Description);
        file.SetLines(r.Lines.Select(l => new ImportLineInput(l.ItemId, l.Quantity, l.UnitPrice, l.Weight, l.Description)).ToList());
    }

    /// <summary>تفصیلی پرونده و سند فاکتور خارجی (کالای در راه ← فروشنده، با مبلغ ارزی).</summary>
    private async Task PostAsync(ImportFile file, CancellationToken ct)
    {
        var supplier = await db.Parties.Where(p => p.Id == file.SupplierId).Select(p => p.DisplayName).FirstAsync(ct);
        await links.SyncAsync(file.Id, $"سفارش خارجی {file.DocNo:000000} - {supplier}", ct);
        if (!file.IsInvoiced) { await posting.UnpostAsync(PurchaseInvoice.Module, ImportFile.DocType, file.Id, ct); return; }
        var fx = new PostingCurrency(file.CurrencyId, file.Amount, file.ExchangeRate!.Value);
        var text = $"فاکتور خارجی {file.InvoiceNo ?? "بی‌شماره"}، پرونده {file.DocNo:000000}";
        await posting.PostAsync(new PostingRequest(PurchaseInvoice.Module, ImportFile.DocType, file.Id, file.InvoiceDate!.Value, PurchaseInvoiceService.Cut($"{text} - {supplier}" + (file.Description is { } d ? $" - {d}" : "")),
        [
            new PostingLine("goods", file.Rials, [new PostingDetail(PostingDetailKind.ImportFile, file.Id)], text), // کالا دارایی غیرپولی است؛ فقط بدهی ارزی می‌ماند
            new PostingLine("payable", file.Rials, [new PostingDetail(PostingDetailKind.Person, file.SupplierId)], text, Currency: fx),
        ]), ct);
    }

    private async Task EnsureNotReceivedAsync(ImportFile file, string action, CancellationToken ct)
    {
        if (await db.PurchaseInvoices.AnyAsync(i => i.ImportFileId == file.Id, ct))
            throw new DomainException($"کالای پرونده {file.DocNo:000000} وارد انبار شده و {action} نمی‌شود؛ اول «برگشت ورود به انبار» را بزنید.");
    }

    private async Task<ImportFile> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.ImportFiles.Include(f => f.Lines).AsQueryable();
        var file = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException($"پرونده خرید خارجی با شناسه {id} پیدا نشد.");
        access.DemandOwner(file.CreatedBy);
        return file;
    }
}

public sealed record ImportCostTypeDto(short Id, string Title, int AccountId, string AccountCode, string AccountTitle, AllocationBasis Basis, bool IsActive);

/// <summary>انواع هزینه خرید خارجی و معین هر کدام.</summary>
public class ImportCostTypeService(IPurchasesDbContext db, IAccessControl access)
{
    public async Task<List<ImportCostTypeDto>> GetAllAsync(CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportView);
        return await db.ImportCostTypes.AsNoTracking().Join(db.Accounts, t => t.AccountId, a => a.Id, (t, a) => new { t, a }).OrderBy(x => x.t.Id).Select(x => new ImportCostTypeDto(x.t.Id, x.t.Title, x.a.Id, x.a.Code, x.a.Title, x.t.Basis, x.t.IsActive)).ToListAsync(ct);
    }

    public async Task<short> SaveAsync(short? id, string title, string accountCode, AllocationBasis basis, bool active, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Code == accountCode, ct) ?? throw new DomainException($"معین {accountCode} پیدا نشد.");
        if (!account.AcceptsImportFile) throw new DomainException($"معین «{account.Code} - {account.Title}» تفصیلی پرونده خرید خارجی (گروه «اعتبارات اسنادی») را در سطح اول نمی‌پذیرد.");
        ImportCostType type;
        if (id is short existing)
        {
            type = await db.ImportCostTypes.FirstOrDefaultAsync(t => t.Id == existing, ct) ?? throw new NotFoundException("نوع هزینه پیدا نشد.");
            if (type.AccountId != account.Id && await db.ImportCosts.AnyAsync(c => c.TypeId == type.Id, ct)) throw new DomainException($"نوع «{type.Title}» در پرونده‌ها به کار رفته است و معینش عوض نمی‌شود؛ یک نوع تازه تعریف کنید.");
        }
        else db.Add(type = new ImportCostType(title, account.Id, basis));
        type.Update(title, account.Id, basis, active);
        if (await db.ImportCostTypes.AnyAsync(t => t.Id != (id ?? 0) && t.Title == type.Title, ct)) throw new DomainException($"نوع هزینه «{type.Title}» قبلاً تعریف شده است.");
        await db.SaveChangesAsync(ct);
        return type.Id;
    }

    public async Task DeleteAsync(short id, CancellationToken ct)
    {
        access.Demand(PurchasePermissions.ImportEdit);
        var type = await db.ImportCostTypes.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("نوع هزینه پیدا نشد.");
        if (await db.ImportCosts.AnyAsync(c => c.TypeId == id, ct)) throw new DomainException($"نوع «{type.Title}» در پرونده‌ها به کار رفته است و حذف نمی‌شود؛ غیرفعالش کنید.");
        db.Remove(type);
        await db.SaveChangesAsync(ct);
    }
}
