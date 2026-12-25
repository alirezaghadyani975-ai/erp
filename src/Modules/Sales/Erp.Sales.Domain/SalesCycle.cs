using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Sales.Domain;

/// <summary>وضعیت پیش‌فاکتور. «فاکتور شده» ذخیره نمی‌شود و از وجود فاکتور با QuoteId معلوم است.</summary>
public enum QuoteStatus : byte
{
    Open = 1,
    Accepted = 2,
    Rejected = 3
}

/// <summary>
/// پیش‌فاکتور (sls.Quotes): قیمت‌دهی به مشتری، بدون سند حسابداری و بدون اثر بر موجودی. حواله فروش و فاکتور فروش از روی آن ساخته
/// می‌شوند؛ وقتی فاکتوری از آن صادر شد قفل است.
/// </summary>
public class Quote : AggregateRoot<long>
{
    private readonly List<QuoteLine> _lines = [];

    private Quote() { } // EF

    public Quote(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt) = (docNo, createdBy, nowUtc);

    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public DateOnly? ValidUntil { get; private set; }
    public int CustomerId { get; private set; }
    public QuoteStatus Status { get; private set; } = QuoteStatus.Open;
    public decimal GrossAmount { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal VatAmount { get; private set; }
    public string? Description { get; private set; }
    /// <summary>شرایط پرداخت و تحویل؛ پایین نسخه چاپی.</summary>
    public string? Terms { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public IReadOnlyList<QuoteLine> Lines => _lines.AsReadOnly();
    public decimal Total => GrossAmount - DiscountAmount + VatAmount;

    public void SetHeader(DateOnly date, DateOnly? validUntil, int customerId, string? description, string? terms)
    {
        if (customerId <= 0) throw new DomainException("مشتری الزامی است.");
        if (validUntil < date) throw new DomainException("تاریخ اعتبار پیش‌فاکتور پیش از تاریخ خودش است.");
        (DocDate, ValidUntil, CustomerId) = (date, validUntil, customerId);
        Description = Lines3.Optional(description, "شرح", 500);
        Terms = Lines3.Optional(terms, "شرایط", 1000);
    }

    /// <summary>جایگزینی کامل ردیف‌ها با همان قاعده مبلغ فاکتور (مقدار × فی − تخفیف، به ریال).</summary>
    public void SetLines(IEnumerable<SalesLineInput> lines)
    {
        var list = lines.ToList();
        if (list.Count == 0) throw new DomainException("حداقل یک ردیف کالا یا خدمت لازم است.");
        if (list.Count > 500) throw new DomainException("تعداد ردیف‌ها بیش از حد مجاز است.");
        _lines.Clear();
        short row = 0;
        foreach (var l in list)
        {
            row++;
            if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
            if (l.Quantity <= 0) throw new DomainException($"ردیف {row}: مقدار باید بزرگتر از صفر باشد.");
            if (l.UnitPrice <= 0) throw new DomainException($"ردیف {row}: فی باید بزرگتر از صفر باشد.");
            if (l.Discount < 0 || l.VatAmount < 0) throw new DomainException($"ردیف {row}: تخفیف و ارزش افزوده منفی نیست.");
            var gross = TradeMath.Gross(l.Quantity, l.UnitPrice);
            var discount = TradeMath.Rial(l.Discount);
            if (discount > gross) throw new DomainException($"ردیف {row}: تخفیف از مبلغ ردیف بیشتر است.");
            _lines.Add(new QuoteLine(row, l.ItemId, Math.Round(l.Quantity, 6), Math.Round(l.UnitPrice, 4), discount, gross - discount, TradeMath.Rial(l.VatAmount),
                Lines3.Optional(l.Description, $"شرح ردیف {row}", 500), l.Pack));
        }
        GrossAmount = _lines.Sum(l => l.Amount + l.Discount);
        DiscountAmount = _lines.Sum(l => l.Discount);
        VatAmount = _lines.Sum(l => l.VatAmount);
    }

    public void ClearLines() => _lines.Clear();

    public void SetStatus(QuoteStatus status) => Status = Enum.IsDefined(status) ? status : throw new DomainException("وضعیت معتبر نیست.");

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

public class QuoteLine
{
    private QuoteLine() { } // EF

    internal QuoteLine(short rowNo, int itemId, decimal quantity, decimal unitPrice, decimal discount, decimal amount, decimal vatAmount, string? description, PackInput? pack) =>
        (RowNo, ItemId, Quantity, UnitPrice, Discount, Amount, VatAmount, Description, PackUnitId, PackQuantity) =
        (rowNo, itemId, quantity, unitPrice, discount, amount, vatAmount, description, pack?.UnitId, pack is null ? null : Math.Round(pack.Quantity, 6));

    public long Id { get; private set; }
    public long QuoteId { get; private set; }
    public short RowNo { get; private set; }
    public int ItemId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    /// <summary>مبلغ پس از تخفیف.</summary>
    public decimal Amount { get; private set; }
    public decimal VatAmount { get; private set; }
    public string? Description { get; private set; }
    /// <summary>مقدار با واحد فرعی، همان‌طور که نوشته شده.</summary>
    public short? PackUnitId { get; private set; }
    public decimal? PackQuantity { get; private set; }
}

/// <summary>لیست قیمت تاریخ‌دار (sls.PriceLists). یکی می‌تواند پیش‌فرض باشد: برای مشتری‌ای که لیست خودش را ندارد.</summary>
public class PriceList : AggregateRoot<int>
{
    private readonly List<PriceListItem> _items = [];

    private PriceList() { } // EF

    public PriceList(string title) => Title = title;

    public string Title { get; private set; } = null!;
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public bool IsDefault { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string? Notes { get; private set; }
    public IReadOnlyList<PriceListItem> Items => _items.AsReadOnly();

    public void Update(string title, DateOnly start, DateOnly? end, bool isDefault, bool isActive, string? notes)
    {
        Title = Lines3.Optional(title, "عنوان لیست قیمت", 100) ?? throw new DomainException("عنوان لیست قیمت الزامی است.");
        if (end < start) throw new DomainException("پایان اعتبار لیست قیمت پیش از شروع آن است.");
        (StartDate, EndDate, IsDefault, IsActive, Notes) = (start, end, isDefault, isActive, Lines3.Optional(notes, "توضیحات", 500));
    }

    /// <summary>قیمت کالاها؛ ردیفی که در ورودی نیست حذف و بقیه سر جا به‌روز می‌شود.</summary>
    public void SetItems(IReadOnlyCollection<(int ItemId, decimal Price)> prices)
    {
        if (prices.GroupBy(p => p.ItemId).Any(g => g.Count() > 1)) throw new DomainException("یک کالا دو بار در لیست قیمت آمده است.");
        if (prices.Any(p => p.Price <= 0)) throw new DomainException("قیمت باید بزرگتر از صفر باشد.");
        _items.RemoveAll(i => prices.All(p => p.ItemId != i.ItemId));
        foreach (var (itemId, price) in prices)
            if (_items.FirstOrDefault(i => i.ItemId == itemId) is { } existing) existing.SetPrice(price);
            else _items.Add(new PriceListItem(itemId, price));
    }

    public bool ValidOn(DateOnly date) => IsActive && StartDate <= date && (EndDate is null || EndDate >= date);
}

public class PriceListItem
{
    private PriceListItem() { } // EF

    internal PriceListItem(int itemId, decimal price) => (ItemId, Price) = (itemId, Math.Round(price, 4));

    public int Id { get; private set; }
    public int PriceListId { get; private set; }
    public int ItemId { get; private set; }
    public decimal Price { get; private set; }

    internal void SetPrice(decimal price) => Price = Math.Round(price, 4);
}

/// <summary>اگر فاکتور مشتری از سقف اعتبارش بگذرد.</summary>
public enum CreditPolicy : byte
{
    Warn = 2,  // هشدار و پرسش از کاربر
    Block = 3  // ممنوع
}

/// <summary>شرایط فروش به مشتری (sls.CustomerTerms): سقف اعتبار، مهلت پرداخت و لیست قیمت. مشتری بی‌ردیف یعنی بدون سقف و شرایط.</summary>
public class CustomerTerms
{
    private CustomerTerms() { } // EF

    public CustomerTerms(int personId) => PersonId = personId;

    public int PersonId { get; private set; }
    public decimal? CreditLimit { get; private set; }
    public CreditPolicy CreditPolicy { get; private set; } = CreditPolicy.Warn;
    public short? TermDays { get; private set; }
    public int? PriceListId { get; private set; }
    public string? Notes { get; private set; }

    public void Update(decimal? limit, CreditPolicy policy, short? termDays, int? priceListId, string? notes)
    {
        if (limit < 0) throw new DomainException("سقف اعتبار منفی نیست؛ برای بدون سقف خالی بگذارید.");
        if (!Enum.IsDefined(policy)) throw new DomainException("تنظیم سقف اعتبار معتبر نیست.");
        if (termDays is < 0 or > 1000) throw new DomainException("مهلت پرداخت باید بین ۰ و ۱۰۰۰ روز باشد.");
        (CreditLimit, CreditPolicy, TermDays, PriceListId, Notes) = (limit, policy, termDays, priceListId, Lines3.Optional(notes, "توضیحات", 500));
    }
}
