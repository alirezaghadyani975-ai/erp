using Erp.Accounting.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Erp.Treasury.Contracts;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

/// <summary>فاکتور فروش، خرید یا هزینه با مانده‌اش (trs.vInvoices، فقط‌خواندنی).</summary>
public sealed class InvoiceRef
{
    public byte Kind { get; init; }
    public long Id { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public int PersonId { get; init; }
    public string? Reference { get; init; }
    public int? AccountId { get; init; }
    public decimal Total { get; init; }
    public decimal Returned { get; init; }
    public decimal Settled { get; init; }
}

/// <summary>دریافت یا پرداخت با مبلغ آزادش (trs.vSettlementSources، فقط‌خواندنی).</summary>
public sealed class SettlementSourceRef
{
    public byte Kind { get; init; }
    public long Id { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public int PersonId { get; init; }
    public int AccountId { get; init; }
    public string TypeTitle { get; init; } = "";
    public decimal Total { get; init; }
    public decimal Voided { get; init; }
    public decimal Settled { get; init; }
}

public sealed record SettlementInput(InvoiceKind InvoiceKind, long InvoiceId, decimal Amount);

/// <param name="Remaining">مانده بدون سهم همین فرم.</param>
/// <param name="Mine">سهم همین دریافت یا پرداخت.</param>
public sealed record OpenInvoiceDto(InvoiceKind Kind, long Id, int DocNo, string Date, string? DueDate, string? Reference, decimal Total, decimal Returned,
    decimal Remaining, decimal Mine, int OverdueDays)
{
    public string Title => $"{SettlementTitles.Of(Kind)} {DocNo:000000}";
    public string Url => SettlementTitles.Url(Kind, Id);
}

public sealed record FreeSourceDto(SettlementSource Kind, long Id, int DocNo, string Date, string TypeTitle, decimal Total, decimal Free)
{
    public string Title => $"{(Kind == SettlementSource.Receipt ? "دریافت" : "پرداخت")} {DocNo:000000}";
    public string Url => $"/treasury/{(Kind == SettlementSource.Receipt ? "receipts" : "payments")}/{Id}";
}

public sealed record PersonSettlementDto(List<OpenInvoiceDto> Invoices, List<FreeSourceDto> Sources);

/// <summary>یک تسویه از دید فاکتور.</summary>
public sealed record InvoicePaymentDto(SettlementSource Kind, long SourceId, int DocNo, string Date, decimal Amount);

public static class SettlementTitles
{
    public static string Of(InvoiceKind kind) => kind switch
    {
        InvoiceKind.Sales => "فاکتور فروش",
        InvoiceKind.Purchase => "فاکتور خرید",
        InvoiceKind.AssetPurchase => "خرید دارایی",
        InvoiceKind.AssetSale => "فروش دارایی",
        InvoiceKind.ImportCost => "هزینه خرید خارجی",
        _ => "شناسایی هزینه"
    };

    public static string Url(InvoiceKind kind, long id) => kind switch
    {
        InvoiceKind.Sales => $"/sales/{id}",
        InvoiceKind.Purchase => $"/purchases/{id}",
        InvoiceKind.AssetPurchase or InvoiceKind.AssetSale => $"/assets/docs/{id}",
        InvoiceKind.ImportCost => $"/purchases/imports/costs/{id}",
        _ => $"/expenses/{id}"
    };
}

/// <summary>
/// تسویه فاکتورها: چه مبلغی از هر دریافت (یا پرداخت) بابت کدام فاکتور است. در خود فرم دریافت و پرداخت، دستی یا خودکار از قدیمی‌ترین،
/// و بعداً در صفحه «تسویه فاکتورها» (حتی وقتی سند دریافت دائم شده، چون سند حسابداری ندارد).
/// </summary>
public class SettlementService(ITreasuryDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IProcessGate gate, ICurrencies currencies) : IInvoiceSettlements
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>فاکتورهایی که پرداختشان می‌تواند تا تأیید فرایند بسته باشد (BuiltInSubject).</summary>
    private static string? GateEntity(InvoiceKind kind) => kind switch { InvoiceKind.Purchase => "PurchaseInvoice", InvoiceKind.Expense => "ExpenseInvoice", _ => null };

    private void DemandView(SettlementSource kind) => access.DemandAny(TreasuryPermissions.SettleView,
        kind == SettlementSource.Receipt ? TreasuryPermissions.ReceiptView : TreasuryPermissions.PaymentView);

    /// <summary>مانده ارزی طرف حساب در معین نوع دریافت/پرداخت (مثبت = بدهکار)؛ ارز بی‌مانده نمی‌آید.</summary>
    public async Task<Dictionary<short, decimal>> CurrencyBalancesAsync(SettlementSource kind, int personId, short typeId, CancellationToken ct)
    {
        DemandView(kind);
        if (await db.TransactionTypes.Where(t => t.Id == typeId).Select(t => (int?)t.AccountId).FirstOrDefaultAsync(ct) is not int account) return [];
        var result = new Dictionary<short, decimal>();
        foreach (var c in await currencies.ListAsync(ct))
            if ((await currencies.PersonBalanceAsync(personId, account, c.Id, Today, ct)).Amount is not 0 and var amount) result[c.Id] = amount;
        return result;
    }

    /// <summary>فاکتورهای باز طرف حساب (هم‌معین با نوع دریافت/پرداخت) به ترتیب سررسید، و فاکتورهایی که همین فرم سهمی از آن‌ها دارد.</summary>
    public async Task<List<OpenInvoiceDto>> OpenAsync(SettlementSource kind, int personId, short typeId, long? sourceId, CancellationToken ct)
    {
        DemandView(kind);
        var account = await db.TransactionTypes.Where(t => t.Id == typeId).Select(t => (int?)t.AccountId).FirstOrDefaultAsync(ct);
        var mine = sourceId is long id
            ? await db.InvoiceSettlements.AsNoTracking().Where(s => s.SourceKind == kind && s.SourceId == id).ToDictionaryAsync(s => (s.InvoiceKind, s.InvoiceId), s => s.Amount, ct)
            : [];
        var kinds = KindsOf(kind);
        var rows = await db.Invoices.Where(i => kinds.Contains(i.Kind) && i.PersonId == personId && i.AccountId == account).ToListAsync(ct);
        return rows.Select(i => ToDto(i, mine.GetValueOrDefault((i.Kind, i.Id)))).Where(i => i.Remaining > 0 || i.Mine > 0)
            .OrderBy(i => i.DueDate ?? i.Date).ThenBy(i => i.DocNo).ToList();
    }

    /// <summary>فاکتورهای باز و دریافت/پرداخت‌های تسویه‌نشده یک طرف حساب.</summary>
    public async Task<PersonSettlementDto> PersonAsync(SettlementSource kind, int personId, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.SettleView);
        var kinds = KindsOf(kind);
        var invoices = await db.Invoices.Where(i => kinds.Contains(i.Kind) && i.PersonId == personId && i.Total - i.Returned > i.Settled).ToListAsync(ct);
        var sources = await db.SettlementSources.Where(s => s.Kind == (byte)kind && s.PersonId == personId && s.Total - s.Voided > s.Settled).ToListAsync(ct);
        return new PersonSettlementDto(
            invoices.Select(i => ToDto(i, 0)).OrderBy(i => i.DueDate ?? i.Date).ThenBy(i => i.DocNo).ToList(),
            sources.OrderBy(s => s.DocDate).ThenBy(s => s.DocNo).Select(s => new FreeSourceDto((SettlementSource)s.Kind, s.Id, s.DocNo, PersianDate.ToPersian(s.DocDate),
                s.TypeTitle, s.Total - s.Voided, s.Total - s.Voided - s.Settled)).ToList());
    }

    /// <summary>نوع دریافت یا پرداختی که معینش با معین این فاکتور یکی است (برای باز کردن فرم از روی فاکتور).</summary>
    public async Task<short?> TypeForAsync(InvoiceKind kind, long invoiceId, CancellationToken ct)
    {
        var receipt = kind is InvoiceKind.Sales or InvoiceKind.AssetSale;
        DemandView(receipt ? SettlementSource.Receipt : SettlementSource.Payment);
        var transactions = receipt ? TransactionKind.Receipt : TransactionKind.Payment;
        return await db.TransactionTypes.Where(t => t.IsActive && t.Kind == transactions && db.Invoices.Any(i => i.Kind == (byte)kind && i.Id == invoiceId && i.AccountId == t.AccountId))
            .OrderBy(t => t.Id).Select(t => (short?)t.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>دریافت‌ها/پرداخت‌هایی که این فاکتور را تسویه کرده‌اند.</summary>
    public async Task<List<InvoicePaymentDto>> OfInvoiceAsync(InvoiceKind kind, long invoiceId, CancellationToken ct)
    {
        DemandView(kind is InvoiceKind.Sales or InvoiceKind.AssetSale ? SettlementSource.Receipt : SettlementSource.Payment);
        return (await (from s in db.InvoiceSettlements.AsNoTracking()
                       join x in db.SettlementSources on new { Kind = (byte)s.SourceKind, Id = s.SourceId } equals new { x.Kind, x.Id }
                       where s.InvoiceKind == (byte)kind && s.InvoiceId == invoiceId
                       orderby x.DocDate, x.DocNo
                       select new { s.SourceKind, s.SourceId, x.DocNo, x.DocDate, s.Amount }).ToListAsync(ct))
            .Select(x => new InvoicePaymentDto(x.SourceKind, x.SourceId, x.DocNo, PersianDate.ToPersian(x.DocDate), x.Amount)).ToList();
    }

    /// <summary>جایگزینی تسویه‌های یک دریافت یا پرداخت از صفحه تسویه.</summary>
    public async Task SaveAsync(SettlementSource kind, long sourceId, List<SettlementInput> lines, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.SettleEdit);
        await using var tx = await uow.BeginAsync(ct);
        await ApplyAsync(kind, sourceId, lines, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// تسویه خودکار: هر دریافت/پرداخت آزاد به ترتیب تاریخ روی فاکتورهای باز همان طرف حساب و همان معین، از قدیمی‌ترین.
    /// بدون شخص = همه. خروجی: تعداد فاکتورهایی که سهمی گرفتند.
    /// </summary>
    public async Task<int> AutoAsync(SettlementSource kind, int? personId, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.SettleEdit);
        var kinds = KindsOf(kind);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"settle:{kind}", ct);
        var sources = await db.SettlementSources.Where(s => s.Kind == (byte)kind && (personId == null || s.PersonId == personId) && s.Total - s.Voided > s.Settled).ToListAsync(ct);
        var people = sources.Select(s => s.PersonId).Distinct().ToList();
        var invoices = await db.Invoices.Where(i => kinds.Contains(i.Kind) && people.Contains(i.PersonId) && i.Total - i.Returned > i.Settled).ToListAsync(ct);
        // فاکتوری که فرایند تأییدش تمام نشده در تقسیم خودکار نمی‌آید
        foreach (var i in invoices.ToList())
            if (GateEntity((InvoiceKind)i.Kind) is { } entity && await gate.BlockReasonAsync(entity, i.Id, ct) is not null) invoices.Remove(i);
        var ids = sources.Select(s => s.Id).ToList();
        var existing = await db.InvoiceSettlements.Where(s => s.SourceKind == kind && ids.Contains(s.SourceId)).ToListAsync(ct);
        var touched = new HashSet<(byte, long)>();
        foreach (var group in sources.GroupBy(s => (s.PersonId, s.AccountId)))
        {
            var open = invoices.Where(i => i.PersonId == group.Key.PersonId && i.AccountId == group.Key.AccountId)
                .OrderBy(i => i.DueDate ?? i.DocDate).ThenBy(i => i.DocDate).ThenBy(i => i.DocNo).Select(i => (Invoice: i, Left: i.Total - i.Returned - i.Settled)).ToList();
            foreach (var s in group.OrderBy(s => s.DocDate).ThenBy(s => s.DocNo))
            {
                var shares = SettlementSplit.OldestFirst(s.Total - s.Voided - s.Settled, open.Select(o => o.Left));
                for (var i = 0; i < open.Count; i++)
                {
                    if (shares[i] <= 0) continue;
                    var inv = open[i].Invoice;
                    if (existing.FirstOrDefault(e => e.SourceId == s.Id && e.InvoiceKind == inv.Kind && e.InvoiceId == inv.Id) is { } e) e.SetAmount(e.Amount + shares[i]);
                    else db.Add(new InvoiceSettlement(kind, s.Id, inv.Kind, inv.Id, shares[i], user.UserId, clock.GetUtcNow().UtcDateTime));
                    open[i] = (inv, open[i].Left - shares[i]);
                    touched.Add((inv.Kind, inv.Id));
                }
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return touched.Count;
    }

    /// <summary>فاکتورهای باز همه طرف‌های حساب با روز دیرکرد (سررسید، یا تاریخ فاکتور اگر سررسید ندارد).</summary>
    public async Task<ReportTable> OpenReportAsync(SettlementSource kind, int? personId, bool overdueOnly, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.SettleView);
        var kinds = KindsOf(kind);
        var rows = await db.Invoices.Where(i => kinds.Contains(i.Kind) && (personId == null || i.PersonId == personId) && i.Total - i.Returned > i.Settled).ToListAsync(ct);
        if (overdueOnly) rows = rows.Where(i => (i.DueDate ?? i.DocDate) < Today).ToList();
        var ids = rows.Select(r => r.PersonId).Distinct().ToList();
        var names = await db.Persons.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        // پول تسویه‌نشده همان طرف حساب کنار مانده فاکتورها، تا معلوم باشد چه مقدارش فقط تسویه نشده است
        var free = (await db.SettlementSources.Where(s => s.Kind == (byte)kind && ids.Contains(s.PersonId) && s.Total - s.Voided > s.Settled)
            .Select(s => new { s.PersonId, Free = s.Total - s.Voided - s.Settled }).ToListAsync(ct)).GroupBy(x => x.PersonId).ToDictionary(g => g.Key, g => g.Sum(x => x.Free));

        Dictionary<string, object?> Cells(string title, IEnumerable<InvoiceRef> list, InvoiceRef? one, decimal? freeAmount)
        {
            var l = list.ToList();
            return new()
            {
                ["title"] = title, ["date"] = one is null ? null : PersianDate.ToPersian(one.DocDate), ["due"] = one?.DueDate is { } due ? PersianDate.ToPersian(due) : null,
                ["total"] = l.Sum(i => i.Total), ["returned"] = l.Sum(i => i.Returned), ["settled"] = l.Sum(i => i.Settled), ["remaining"] = l.Sum(Left),
                ["overdue"] = l.Where(i => Overdue(i) > 0).Sum(Left), ["days"] = (decimal)l.Max(Overdue), ["free"] = freeAmount,
            };
        }
        var table = rows.GroupBy(r => r.PersonId).Select(g => new ReportRow(Cells(names.GetValueOrDefault(g.Key, "?"), g, null, free.GetValueOrDefault(g.Key)),
                g.OrderBy(i => i.DueDate ?? i.DocDate).ThenBy(i => i.DocNo)
                    .Select(i => new ReportRow(Cells($"{SettlementTitles.Of((InvoiceKind)i.Kind)} {i.DocNo:000000}{(i.Reference is null ? "" : $" ({i.Reference})")}", [i], i, null))).ToList()))
            .OrderByDescending(r => (decimal)r["remaining"]!).ToList();
        var customer = kind == SettlementSource.Receipt;
        return new ReportTable(customer ? "فاکتورهای باز مشتریان" : "فاکتورهای باز تأمین‌کنندگان",
            [$"تا تاریخ {PersianDate.ToPersian(Today)}{(overdueOnly ? "، فقط سررسیدگذشته" : "")}", "مانده = مبلغ فاکتور − برگشت − تسویه‌شده. فاکتور بی‌سررسید از تاریخ خودش دیرکرد دارد."],
            [
                new("title", customer ? "مشتری / فاکتور" : "تأمین‌کننده / فاکتور"), new("date", "تاریخ", ReportColumnKind.Code), new("due", "سررسید", ReportColumnKind.Code),
                new("total", "مبلغ", ReportColumnKind.Amount), new("returned", "برگشت", ReportColumnKind.Amount), new("settled", "تسویه‌شده", ReportColumnKind.Amount),
                new("remaining", "مانده", ReportColumnKind.Amount), new("overdue", "سررسیدگذشته", ReportColumnKind.Amount), new("days", "روز دیرکرد", ReportColumnKind.Number, Sum: false),
                new("free", customer ? "دریافت تسویه‌نشده" : "پرداخت تسویه‌نشده", ReportColumnKind.Amount),
            ], table, true, "فاکتورها");
    }

    // ---------------- از فرم دریافت/پرداخت و فاکتورها (بدون کنترل مجوز؛ داخل تراکنش خودشان) ----------------

    /// <summary>جایگزینی تسویه‌های یک دریافت یا پرداخت بعد از ذخیره خودش.</summary>
    internal async Task ApplyAsync(SettlementSource kind, long sourceId, IReadOnlyCollection<SettlementInput> lines, CancellationToken ct)
    {
        await uow.LockAsync($"settle:{kind}", ct);
        var wanted = lines.Where(l => l.Amount > 0).ToList();
        if (wanted.GroupBy(l => (l.InvoiceKind, l.InvoiceId)).Any(g => g.Count() > 1)) throw new DomainException("یک فاکتور دو بار در تسویه آمده است.");
        var old = await db.InvoiceSettlements.Where(s => s.SourceKind == kind && s.SourceId == sourceId).ToListAsync(ct);
        foreach (var s in old.Where(o => wanted.All(w => (byte)w.InvoiceKind != o.InvoiceKind || w.InvoiceId != o.InvoiceId))) db.Remove(s);
        await db.SaveChangesAsync(ct);
        if (wanted.Count == 0) return;

        var source = await db.SettlementSources.FirstOrDefaultAsync(s => s.Kind == (byte)kind && s.Id == sourceId, ct)
                     ?? throw new DomainException("فرم اول دوره فاکتور تسویه نمی‌کند.");
        if (wanted.Sum(w => w.Amount) > source.Total - source.Voided)
            throw new DomainException($"جمع تسویه فاکتورها ({wanted.Sum(w => w.Amount):#,0}) از مبلغ فرم ({source.Total - source.Voided:#,0}) بیشتر است.");
        var ids = wanted.Select(w => w.InvoiceId).ToList();
        var kinds = KindsOf(kind);
        var invoices = await db.Invoices.Where(i => kinds.Contains(i.Kind) && ids.Contains(i.Id)).ToDictionaryAsync(i => (i.Kind, i.Id), ct);
        foreach (var w in wanted)
        {
            var i = invoices.GetValueOrDefault(((byte)w.InvoiceKind, w.InvoiceId)) ?? throw new DomainException("فاکتور انتخاب‌شده برای تسویه پیدا نشد.");
            var title = $"{SettlementTitles.Of(w.InvoiceKind)} {i.DocNo:000000}";
            if (i.PersonId != source.PersonId) throw new DomainException($"{title} مال این طرف حساب نیست.");
            if (i.AccountId != source.AccountId) throw new DomainException($"معین «{source.TypeTitle}» با معین {title} یکی نیست؛ این فرم آن را تسویه نمی‌کند.");
            if (Mine(w) is null && GateEntity(w.InvoiceKind) is { } entity) await gate.DemandApprovedAsync(entity, i.Id, ct);
            var left = i.Total - i.Returned - i.Settled + (Mine(w)?.Amount ?? 0);
            if (w.Amount > left) throw new DomainException($"مانده {title} فقط {left:#,0} ریال است؛ {w.Amount:#,0} ریال برایش نوشته شده است.");
        }
        // اول کم‌شدن‌ها ذخیره می‌شوند تا جمع در هیچ لحظه‌ای از مبلغ فرم بیشتر نشود (تریگر)
        InvoiceSettlement? Mine(SettlementInput w) => old.FirstOrDefault(o => o.InvoiceKind == (byte)w.InvoiceKind && o.InvoiceId == w.InvoiceId);
        foreach (var w in wanted.Where(w => Mine(w)?.Amount > w.Amount)) Mine(w)!.SetAmount(w.Amount);
        await db.SaveChangesAsync(ct);
        foreach (var w in wanted)
            if (Mine(w) is not { } mine) db.Add(new InvoiceSettlement(kind, sourceId, (byte)w.InvoiceKind, w.InvoiceId, w.Amount, user.UserId, clock.GetUtcNow().UtcDateTime));
            else if (mine.Amount < w.Amount) mine.SetAmount(w.Amount);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>بعد از تغییر خود دریافت/پرداخت یا عودت چکش: تسویه‌ای که دیگر جا ندارد (از آخرین) برداشته می‌شود.</summary>
    internal async Task FitSourceAsync(SettlementSource kind, long sourceId, CancellationToken ct)
    {
        var lines = await db.InvoiceSettlements.Where(s => s.SourceKind == kind && s.SourceId == sourceId).ToListAsync(ct);
        if (lines.Count == 0) return;
        var source = await db.SettlementSources.FirstOrDefaultAsync(s => s.Kind == (byte)kind && s.Id == sourceId, ct);
        var kinds = KindsOf(kind);
        var ids = lines.Select(l => l.InvoiceId).ToList();
        var invoices = await db.Invoices.Where(i => kinds.Contains(i.Kind) && ids.Contains(i.Id)).ToListAsync(ct);
        bool Matches(InvoiceSettlement s) => source is not null && invoices.Any(i => i.Kind == s.InvoiceKind && i.Id == s.InvoiceId && i.PersonId == source.PersonId && i.AccountId == source.AccountId);
        await TrimAsync(lines, Matches, source is null ? 0 : source.Total - source.Voided, ct);
    }

    internal async Task RemoveSourceAsync(SettlementSource kind, long sourceId, CancellationToken ct) =>
        await TrimAsync(await db.InvoiceSettlements.Where(s => s.SourceKind == kind && s.SourceId == sourceId).ToListAsync(ct), _ => false, 0, ct);

    public async Task FitAsync(InvoiceKind kind, long invoiceId, CancellationToken ct)
    {
        var lines = await db.InvoiceSettlements.Where(s => s.InvoiceKind == (byte)kind && s.InvoiceId == invoiceId).ToListAsync(ct);
        if (lines.Count == 0) return;
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Kind == (byte)kind && i.Id == invoiceId, ct);
        var ids = lines.Select(l => l.SourceId).ToList();
        var sourceKind = lines[0].SourceKind;
        var sources = await db.SettlementSources.Where(s => s.Kind == (byte)sourceKind && ids.Contains(s.Id)).ToListAsync(ct);
        bool Matches(InvoiceSettlement s) => invoice is not null && sources.Any(x => x.Id == s.SourceId && x.PersonId == invoice.PersonId && x.AccountId == invoice.AccountId);
        await TrimAsync(lines, Matches, invoice is null ? 0 : invoice.Total - invoice.Returned, ct);
    }

    public async Task RemoveAsync(InvoiceKind kind, long invoiceId, CancellationToken ct) =>
        await TrimAsync(await db.InvoiceSettlements.Where(s => s.InvoiceKind == (byte)kind && s.InvoiceId == invoiceId).ToListAsync(ct), _ => false, 0, ct);

    public async Task<IReadOnlyDictionary<long, InvoiceSettlementStatus>> StatusAsync(InvoiceKind kind, IReadOnlyCollection<long> invoiceIds, CancellationToken ct)
    {
        var ids = invoiceIds.ToList();
        return await db.Invoices.Where(i => i.Kind == (byte)kind && ids.Contains(i.Id)).Select(i => new { i.Id, Due = i.Total - i.Returned, i.Settled })
            .ToDictionaryAsync(x => x.Id, x => new InvoiceSettlementStatus(x.Due, x.Settled), ct);
    }

    // ------------------------------------------------------------------

    private async Task TrimAsync(List<InvoiceSettlement> lines, Func<InvoiceSettlement, bool> keep, decimal capacity, CancellationToken ct)
    {
        foreach (var s in lines.OrderBy(l => l.Id))
        {
            var amount = keep(s) ? Math.Min(s.Amount, capacity) : 0;
            capacity -= amount;
            if (amount <= 0) db.Remove(s);
            else if (amount != s.Amount) s.SetAmount(amount);
        }
        await db.SaveChangesAsync(ct);
    }

    private static List<byte> KindsOf(SettlementSource kind) =>
        kind == SettlementSource.Receipt ? [(byte)InvoiceKind.Sales, (byte)InvoiceKind.AssetSale] : [(byte)InvoiceKind.Purchase, (byte)InvoiceKind.Expense, (byte)InvoiceKind.AssetPurchase, (byte)InvoiceKind.ImportCost];

    private static decimal Left(InvoiceRef i) => i.Total - i.Returned - i.Settled;

    private int Overdue(InvoiceRef i) => Math.Max(0, Today.DayNumber - (i.DueDate ?? i.DocDate).DayNumber);

    private OpenInvoiceDto ToDto(InvoiceRef i, decimal mine) => new((InvoiceKind)i.Kind, i.Id, i.DocNo, PersianDate.ToPersian(i.DocDate),
        i.DueDate is { } d ? PersianDate.ToPersian(d) : null, i.Reference, i.Total, i.Returned, Left(i) + mine, mine, Overdue(i));
}
