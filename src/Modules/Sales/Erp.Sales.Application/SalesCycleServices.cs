using Erp.Inventory.Contracts;
using Erp.Sales.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Sales.Application;

/// <summary>بدهی مشتری (sls.vCustomerExposure، فقط‌خواندنی).</summary>
public sealed class ExposureRef
{
    public int PersonId { get; init; }
    /// <summary>مانده معین طلب فاکتور فروش؛ منفی = بستانکار.</summary>
    public decimal Balance { get; init; }
    public decimal OpenCheques { get; init; }
    public decimal BouncedCheques { get; init; }
}

// ---------------------------------------------------------------------- مشتری

/// <summary>وضعیت مشتری برای فرم فروش.</summary>
/// <param name="Exposure">جمع آنچه مشتری هنوز نقد نکرده: مانده + چک وصول‌نشده + چک برگشتی و حقوقی.</param>
/// <param name="Room">جای خالی تا سقف؛ null = بدون سقف.</param>
public sealed record CustomerStatusDto(int PersonId, string Name, decimal Balance, decimal OpenCheques, decimal BouncedCheques, decimal Exposure,
    decimal? CreditLimit, decimal? Room, CreditPolicy CreditPolicy, short? TermDays, int? PriceListId, string? PriceList, string? Notes, bool IsActive = true);

public sealed record SaveCustomerTermsRequest(decimal? CreditLimit, CreditPolicy CreditPolicy, short? TermDays, int? PriceListId, string? Notes);

/// <summary>اعتبار، مهلت و لیست قیمت مشتریان، و کنترل سقف اعتبار در فاکتور فروش.</summary>
public class CustomerTermsService(ISalesDbContext db, IUnitOfWork uow, IAccessControl access, Confirmations confirmations)
{
    /// <summary>مشتریانی که گردش، بدهی یا شرایط دارند، یا با جستجوی نام.</summary>
    public async Task<List<CustomerStatusDto>> ListAsync(string? term, bool withTermsOnly, CancellationToken ct)
    {
        access.Demand(SalesPermissions.CustomerView);
        var query = from c in db.Customers
                    join x in db.Exposures on c.Id equals x.PersonId
                    join t in db.CustomerTerms on c.Id equals t.PersonId into ts
                    from t in ts.DefaultIfEmpty()
                    select new { c, x, t };
        term = PersianText.NormalizeOrNull(term);
        if (term is not null) query = query.Where(q => q.c.DisplayName.Contains(term));
        else query = query.Where(q => q.t != null || (!withTermsOnly && (q.x.Balance != 0 || q.x.OpenCheques != 0 || q.x.BouncedCheques != 0 || db.SalesInvoices.Any(i => i.CustomerId == q.c.Id))));
        var rows = await query.ToListAsync(ct);
        var lists = await db.PriceLists.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Title, ct);
        return rows.Select(r => ToDto(r.c, r.x, r.t, lists)).OrderByDescending(r => r.Exposure).ToList();
    }

    /// <summary>وضعیت یک مشتری برای فرم پیش‌فاکتور و فاکتور.</summary>
    public async Task<CustomerStatusDto?> StatusAsync(int personId, CancellationToken ct)
    {
        access.DemandAny(SalesPermissions.CustomerView, SalesPermissions.InvoiceView, SalesPermissions.QuoteView, SalesPermissions.OrderView);
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == personId, ct);
        if (customer is null) return null;
        var x = await db.Exposures.FirstAsync(e => e.PersonId == personId, ct);
        var terms = await db.CustomerTerms.AsNoTracking().FirstOrDefaultAsync(t => t.PersonId == personId, ct);
        var lists = await db.PriceLists.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Title, ct);
        return ToDto(customer, x, terms, lists);
    }

    public async Task SaveAsync(int personId, SaveCustomerTermsRequest r, CancellationToken ct)
    {
        access.Demand(SalesPermissions.CustomerEdit);
        if (!await db.Customers.AnyAsync(c => c.Id == personId, ct)) throw new NotFoundException("مشتری پیدا نشد.");
        if (r.PriceListId is int pl && !await db.PriceLists.AnyAsync(l => l.Id == pl, ct)) throw new DomainException("لیست قیمت پیدا نشد.");
        await using var tx = await uow.BeginAsync(ct);
        var terms = await db.CustomerTerms.FirstOrDefaultAsync(t => t.PersonId == personId, ct);
        if (terms is null) db.Add(terms = new CustomerTerms(personId));
        terms.Update(r.CreditLimit, r.CreditPolicy, r.TermDays, r.PriceListId, r.Notes);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// بعد از صدور سند فاکتور (داخل تراکنشش): اگر بدهی مشتری از سقف اعتبارش بگذرد، طبق تنظیم مشتری رد یا از کاربر پرسیده می‌شود.
    /// اصلاحی که مبلغ فاکتور را زیاد نمی‌کند کنترل نمی‌شود.
    /// </summary>
    /// <param name="extra">مبلغی که هنوز در مانده مشتری نیست (سفارش سند ندارد).</param>
    internal async Task DemandCreditAsync(CustomerRef customer, CancellationToken ct, decimal extra = 0, string document = "فاکتور")
    {
        var terms = await db.CustomerTerms.AsNoTracking().FirstOrDefaultAsync(t => t.PersonId == customer.Id, ct);
        if (terms?.CreditLimit is not decimal limit) return;
        var x = await db.Exposures.FirstAsync(e => e.PersonId == customer.Id, ct);
        var exposure = Exposure(x) + extra;
        if (exposure <= limit) return;
        var cheques = x.OpenCheques + x.BouncedCheques;
        var message = $"بدهی «{customer.DisplayName}» با این {document} {exposure:#,0} ریال می‌شود{(cheques > 0 ? $" ({cheques:#,0} آن چک وصول‌نشده)" : "")} و از سقف اعتبارش ({limit:#,0}) {exposure - limit:#,0} ریال بیشتر است";
        if (terms.CreditPolicy == CreditPolicy.Block) throw new DomainException($"{message}. طبق شرایط این مشتری {document} ثبت نمی‌شود.");
        confirmations.Demand($"credit:{customer.Id}", $"{message}. باز هم ثبت شود؟");
    }

    private static decimal Exposure(ExposureRef x) => x.Balance + x.OpenCheques + x.BouncedCheques;

    private static CustomerStatusDto ToDto(CustomerRef c, ExposureRef x, CustomerTerms? t, Dictionary<int, string> lists) => new(c.Id, c.DisplayName, x.Balance, x.OpenCheques, x.BouncedCheques,
        Exposure(x), t?.CreditLimit, t?.CreditLimit - Exposure(x), t?.CreditPolicy ?? CreditPolicy.Warn, t?.TermDays, t?.PriceListId,
        t?.PriceListId is int l ? lists.GetValueOrDefault(l) : null, t?.Notes, c.IsActive);
}

// ---------------------------------------------------------------------- لیست قیمت

public sealed record PriceListDto(int Id, string Title, string StartDate, string? EndDate, bool IsDefault, bool IsActive, string? Notes, int ItemCount, int CustomerCount);

public sealed record PriceListItemDto(int ItemId, string Code, string Title, string UnitTitle, decimal? ItemPrice, decimal Price);

public sealed record PriceListDetailsDto(PriceListDto List, List<PriceListItemDto> Items);

public sealed record SavePriceListRequest(string Title, string StartDate, string? EndDate, bool IsDefault, bool IsActive, string? Notes, List<PriceInput> Items);

public sealed record PriceInput(int ItemId, decimal Price);

/// <summary>لیست‌های قیمت و پیدا کردن قیمت فروش: لیست خود مشتری، بعد لیست پیش‌فرض، بعد قیمت فروش خود کالا.</summary>
public class PriceListService(ISalesDbContext db, IUnitOfWork uow, IAccessControl access)
{
    /// <summary>فهرست (آزاد؛ فرم مشتری لازمش دارد).</summary>
    public async Task<List<PriceListDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        var lists = await db.PriceLists.AsNoTracking().Where(l => includeInactive || l.IsActive)
            .Select(l => new { l, Items = l.Items.Count, Customers = db.CustomerTerms.Count(t => t.PriceListId == l.Id) }).ToListAsync(ct);
        return lists.OrderByDescending(x => x.l.IsDefault).ThenByDescending(x => x.l.StartDate).Select(x => ToDto(x.l, x.Items, x.Customers)).ToList();
    }

    public async Task<PriceListDetailsDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(SalesPermissions.PriceListView);
        var l = await db.PriceLists.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("لیست قیمت پیدا نشد.");
        var ids = l.Items.Select(i => i.ItemId).ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        return new PriceListDetailsDto(ToDto(l, l.Items.Count, await db.CustomerTerms.CountAsync(t => t.PriceListId == id, ct)),
            l.Items.Where(i => items.ContainsKey(i.ItemId)).Select(i => new PriceListItemDto(i.ItemId, items[i.ItemId].Code, items[i.ItemId].Title, items[i.ItemId].UnitTitle, items[i.ItemId].SalesPrice, i.Price))
                .OrderBy(i => i.Code).ToList());
    }

    public async Task<int> SaveAsync(int? id, SavePriceListRequest r, CancellationToken ct)
    {
        access.Demand(SalesPermissions.PriceListEdit);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("pricelist", ct);
        PriceList list;
        if (id is int existing) list = await db.PriceLists.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("لیست قیمت پیدا نشد.");
        else db.Add(list = new PriceList(r.Title));
        var (start, end) = (PersianDate.Parse(r.StartDate), string.IsNullOrWhiteSpace(r.EndDate) ? (DateOnly?)null : PersianDate.Parse(r.EndDate));
        list.Update(r.Title, start, end, r.IsDefault, r.IsActive, r.Notes);
        if (await db.PriceLists.AnyAsync(x => x.Id != list.Id && x.Title == list.Title, ct)) throw new DomainException($"لیست قیمت «{list.Title}» قبلاً تعریف شده است.");
        // در هر تاریخ حداکثر یک لیست پیش‌فرض
        if (list is { IsDefault: true, IsActive: true })
            if (await db.PriceLists.Where(x => x.Id != list.Id && x.IsDefault && x.IsActive && (x.EndDate == null || x.EndDate >= start) && (end == null || x.StartDate <= end))
                    .Select(x => x.Title).FirstOrDefaultAsync(ct) is { } other)
                throw new DomainException($"در این بازه لیست «{other}» پیش‌فرض است؛ اول پایان اعتبارش را مشخص کنید.");
        var ids = r.Items.Select(i => i.ItemId).ToList();
        if (await db.Items.CountAsync(i => ids.Contains(i.Id), ct) != ids.Distinct().Count()) throw new DomainException("کالای یکی از ردیف‌ها پیدا نشد.");
        list.SetItems(r.Items.Select(i => (i.ItemId, i.Price)).ToList());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return list.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(SalesPermissions.PriceListEdit);
        var list = await db.PriceLists.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("لیست قیمت پیدا نشد.");
        if (await db.CustomerTerms.CountAsync(t => t.PriceListId == id, ct) is > 0 and var n)
            throw new DomainException($"لیست «{list.Title}» به {n} مشتری داده شده و حذف نمی‌شود؛ غیرفعالش کنید.");
        db.Remove(list);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>قیمت فروش کالاها برای این مشتری در این تاریخ (فقط کالاهایی که در لیستی هستند؛ برای بقیه قیمت خود کالا).</summary>
    public async Task<Dictionary<int, decimal>> PricesAsync(int? customerId, string? date, CancellationToken ct)
    {
        access.DemandAny(SalesPermissions.InvoiceView, SalesPermissions.QuoteView, SalesPermissions.OrderView);
        if (!PersianDate.TryParse(date, out var day)) return [];
        var own = customerId is int c ? await db.CustomerTerms.Where(t => t.PersonId == c).Select(t => t.PriceListId).FirstOrDefaultAsync(ct) : null;
        var lists = await db.PriceLists.AsNoTracking().Include(l => l.Items).Where(l => (l.Id == own || l.IsDefault) && l.IsActive && l.StartDate <= day && (l.EndDate == null || l.EndDate >= day)).ToListAsync(ct);
        var result = new Dictionary<int, decimal>();
        foreach (var l in lists.OrderBy(l => l.Id == own ? 1 : 0)) // لیست خود مشتری روی پیش‌فرض می‌نشیند
            foreach (var i in l.Items) result[i.ItemId] = i.Price;
        return result;
    }

    private static PriceListDto ToDto(PriceList l, int items, int customers) => new(l.Id, l.Title, PersianDate.ToPersian(l.StartDate),
        l.EndDate is { } e ? PersianDate.ToPersian(e) : null, l.IsDefault, l.IsActive, l.Notes, items, customers);
}

// ---------------------------------------------------------------------- پیش‌فاکتور

public sealed record SaveQuoteRequest(string Date, string? ValidUntil, int CustomerId, string? Description, string? Terms, List<SalesLineRequest> Lines);

/// <param name="InvoiceNo">شماره اولین فاکتوری که از این پیش‌فاکتور صادر شده.</param>
public sealed record QuoteListItemDto(long Id, int DocNo, string Date, string? ValidUntil, string CustomerName, decimal Total, QuoteStatus Status, bool Expired,
    int? InvoiceNo, string? Description, int? OrderNo = null);

public sealed record QuoteLineDto(long Id, short RowNo, int ItemId, string ItemCode, string ItemTitle, string UnitTitle, ItemKind ItemKind, decimal Quantity,
    decimal UnitPrice, decimal Discount, decimal Amount, decimal VatAmount, string? Description, PackInput? Pack = null, string? PackUnit = null);

public sealed record QuoteInvoiceDto(long Id, int DocNo);

public sealed record QuoteDto(long Id, int DocNo, string Date, string? ValidUntil, int CustomerId, string CustomerName, QuoteStatus Status, bool Expired,
    decimal GrossAmount, decimal DiscountAmount, decimal VatAmount, decimal Total, string? Description, string? Terms, List<QuoteLineDto> Lines, List<QuoteInvoiceDto> Invoices)
{
    /// <summary>سفارش فروشی که از این پیش‌فاکتور ثبت شده؛ پیش‌فاکتور با آن قفل می‌شود.</summary>
    public QuoteInvoiceDto? Order { get; init; }
}

/// <summary>پیش‌فاکتور: بدون سند و بدون اثر بر موجودی؛ حواله و فاکتور فروش از روی آن پر می‌شوند.</summary>
public class QuoteService(ISalesDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IItemPacks packs)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <param name="latest">فقط این تعداد تازه‌ترین فرم (فهرست کنار فرم روی داده سنگین).</param>
    public async Task<List<QuoteListItemDto>> ListAsync(string? term, string? fromDate, string? toDate, CancellationToken ct, int? latest = null)
    {
        access.Demand(SalesPermissions.QuoteView);
        var query = db.Quotes.AsNoTracking();
        if (access.OwnDocsOnly) query = query.Where(q => q.CreatedBy == access.UserId);
        if (!string.IsNullOrWhiteSpace(fromDate)) { var f = PersianDate.Parse(fromDate); query = query.Where(q => q.DocDate >= f); }
        if (!string.IsNullOrWhiteSpace(toDate)) { var t = PersianDate.Parse(toDate); query = query.Where(q => q.DocDate <= t); }
        var rows = await query.OrderByDescending(q => q.DocDate).ThenByDescending(q => q.DocNo).Take(latest ?? int.MaxValue).Select(q => new
        {
            q.Id, q.DocNo, q.DocDate, q.ValidUntil, q.Status, Total = q.GrossAmount - q.DiscountAmount + q.VatAmount, q.Description,
            Customer = db.Customers.Where(c => c.Id == q.CustomerId).Select(c => c.DisplayName).FirstOrDefault(),
            Invoice = db.SalesInvoices.Where(i => i.QuoteId == q.Id).OrderBy(i => i.DocNo).Select(i => (int?)i.DocNo).FirstOrDefault(),
            Order = db.Orders.Where(o => o.QuoteId == q.Id).Select(o => (int?)o.DocNo).FirstOrDefault()
        }).ToListAsync(ct);
        term = PersianText.NormalizeOrNull(term);
        if (term is not null) rows = rows.Where(r => (r.Customer ?? "").Contains(term) || (r.Description ?? "").Contains(term) || r.DocNo.ToString() == term).ToList();
        return rows.Select(r => new QuoteListItemDto(r.Id, r.DocNo, PersianDate.ToPersian(r.DocDate), r.ValidUntil is { } v ? PersianDate.ToPersian(v) : null, r.Customer ?? "?",
            r.Total, r.Status, Expired(r.ValidUntil, r.Status, r.Invoice is not null || r.Order is not null), r.Invoice, r.Description, r.Order)).ToList();
    }

    public async Task<QuoteDto> GetAsync(long id, CancellationToken ct)
    {
        access.DemandAny(SalesPermissions.QuoteView, SalesPermissions.InvoiceCreate, SalesPermissions.OrderCreate);
        var q = await LoadAsync(id, false, ct);
        var ids = q.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var customer = await db.Customers.Where(c => c.Id == q.CustomerId).Select(c => c.DisplayName).FirstOrDefaultAsync(ct);
        var invoices = await db.SalesInvoices.Where(i => i.QuoteId == id).OrderBy(i => i.DocNo).Select(i => new QuoteInvoiceDto(i.Id, i.DocNo)).ToListAsync(ct);
        var order = await db.Orders.Where(o => o.QuoteId == id).Select(o => new QuoteInvoiceDto(o.Id, o.DocNo)).FirstOrDefaultAsync(ct);
        var units = await db.Units.ToDictionaryAsync(u => u.Id, u => u.Title, ct);
        return new QuoteDto(q.Id, q.DocNo, PersianDate.ToPersian(q.DocDate), q.ValidUntil is { } v ? PersianDate.ToPersian(v) : null, q.CustomerId, customer ?? "?", q.Status,
            Expired(q.ValidUntil, q.Status, invoices.Count > 0 || order is not null), q.GrossAmount, q.DiscountAmount, q.VatAmount, q.Total, q.Description, q.Terms,
            q.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var i = items.GetValueOrDefault(l.ItemId);
                return new QuoteLineDto(l.Id, l.RowNo, l.ItemId, i?.Code ?? "?", i?.Title ?? "?", i?.UnitTitle ?? "", i?.Kind ?? ItemKind.Goods, l.Quantity, l.UnitPrice, l.Discount, l.Amount,
                    l.VatAmount, l.Description, l.PackUnitId is short u ? new PackInput(u, l.PackQuantity!.Value) : null, l.PackUnitId is short pu ? units.GetValueOrDefault(pu) : null);
            }).ToList(), invoices) { Order = order };
    }

    public async Task<long> CreateAsync(SaveQuoteRequest r, CancellationToken ct)
    {
        access.Demand(SalesPermissions.QuoteCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:Quote", ct);
        var quote = new Quote((await db.Quotes.MaxAsync(q => (int?)q.DocNo, ct) ?? 0) + 1, user.UserId, clock.GetUtcNow().UtcDateTime);
        await ApplyAsync(quote, r, ct);
        db.Add(quote);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return quote.Id;
    }

    public async Task UpdateAsync(long id, SaveQuoteRequest r, CancellationToken ct)
    {
        access.Demand(SalesPermissions.QuoteEdit);
        await using var tx = await uow.BeginAsync(ct);
        var quote = await LoadAsync(id, true, ct);
        await EnsureNotInvoicedAsync(id, "اصلاح", ct);
        quote.ClearLines();
        await db.SaveChangesAsync(ct); // شماره ردیف یکتاست
        await ApplyAsync(quote, r, ct);
        quote.Touch(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>پاسخ مشتری: تأیید، رد یا دوباره باز.</summary>
    public async Task SetStatusAsync(long id, QuoteStatus status, CancellationToken ct)
    {
        access.Demand(SalesPermissions.QuoteEdit);
        var quote = await LoadAsync(id, true, ct);
        await EnsureNotInvoicedAsync(id, "تغییر وضعیت", ct);
        quote.SetStatus(status);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(SalesPermissions.QuoteDelete);
        var quote = await LoadAsync(id, true, ct);
        await EnsureNotInvoicedAsync(id, "حذف", ct);
        db.Remove(quote);
        await db.SaveChangesAsync(ct);
    }

    private async Task ApplyAsync(Quote quote, SaveQuoteRequest r, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == r.CustomerId, ct) ?? throw new DomainException("مشتری انتخاب نشده یا پیدا نشد.");
        if (!customer.IsActive && customer.Id != quote.CustomerId) throw new DomainException($"شخص «{customer.DisplayName}» غیرفعال است.");
        var ids = r.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var row = 0;
        foreach (var l in r.Lines)
        {
            row++;
            var item = items.GetValueOrDefault(l.ItemId) ?? throw new DomainException($"ردیف {row}: کالا انتخاب نشده یا پیدا نشد.");
            if (!item.IsActive) throw new DomainException($"ردیف {row}: «{item.Title}» غیرفعال است.");
            if (item.VatExempt && l.VatAmount != 0) throw new DomainException($"ردیف {row}: «{item.Title}» معاف از ارزش افزوده است.");
        }
        await packs.DemandAsync(r.Lines.Select(l => (l.ItemId, l.Quantity, l.Pack)).ToList(), ct);
        quote.SetHeader(PersianDate.Parse(r.Date), string.IsNullOrWhiteSpace(r.ValidUntil) ? null : PersianDate.Parse(r.ValidUntil), customer.Id, r.Description, r.Terms);
        quote.SetLines(r.Lines.Select(l => new SalesLineInput(l.ItemId, l.Quantity, l.UnitPrice, l.Discount, l.VatAmount, l.Description, Pack: l.Pack)));
    }

    private bool Expired(DateOnly? validUntil, QuoteStatus status, bool invoiced) => !invoiced && status == QuoteStatus.Open && validUntil < Today;

    private async Task EnsureNotInvoicedAsync(long id, string action, CancellationToken ct)
    {
        if (await db.SalesInvoices.Where(i => i.QuoteId == id).Select(i => (int?)i.DocNo).FirstOrDefaultAsync(ct) is int no)
            throw new DomainException($"از این پیش‌فاکتور فاکتور فروش {no:000000} صادر شده و {action} نمی‌شود.");
        if (await db.Orders.Where(o => o.QuoteId == id).Select(o => (int?)o.DocNo).FirstOrDefaultAsync(ct) is int order)
            throw new DomainException($"از این پیش‌فاکتور سفارش فروش {order:000000} ثبت شده و {action} نمی‌شود.");
    }

    private async Task<Quote> LoadAsync(long id, bool tracking, CancellationToken ct)
    {
        var query = db.Quotes.Include(q => q.Lines).AsQueryable();
        var quote = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(q => q.Id == id, ct) ?? throw new NotFoundException($"پیش‌فاکتور با شناسه {id} پیدا نشد.");
        access.DemandOwner(quote.CreatedBy);
        return quote;
    }
}
