using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Purchases.Domain;

/// <summary>مبنای سرشکن یک هزینه روی کالاهای پرونده.</summary>
public enum AllocationBasis : byte
{
    Value = 1,
    Quantity = 2,
    Weight = 3
}

/// <param name="UnitPrice">به ارز پرونده.</param>
/// <param name="Weight">وزن کل ردیف؛ فقط اگر هزینه‌ای با وزن سرشکن شود لازم است.</param>
public sealed record ImportLineInput(int ItemId, decimal Quantity, decimal UnitPrice, decimal? Weight, string? Description);

/// <summary>
/// پرونده خرید خارجی (pur.ImportFiles): یک محموله با یک فروشنده و یک ارز. با تاریخ و نرخ فاکتور، سند «کالای در راه» و بدهی ارزی صادر می‌شود؛
/// هزینه‌ها (<see cref="ImportCost"/>) در معین‌های سفارشات خارجی جمع می‌شوند و همه با رسیدن کالا به بهای رسیدها می‌روند.
/// </summary>
public class ImportFile : AggregateRoot<long>
{
    public const string DocType = "pur_import";

    private readonly List<ImportLine> _lines = [];

    private ImportFile() { } // EF

    public ImportFile(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt) = (docNo, createdBy, nowUtc);

    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public int SupplierId { get; private set; }
    public short CurrencyId { get; private set; }
    public long? OrderId { get; private set; }
    /// <summary>شماره ثبت سفارش.</summary>
    public string? RegistrationNo { get; private set; }
    public string? Incoterm { get; private set; }
    public string? InvoiceNo { get; private set; }
    /// <summary>تاریخ انتقال مالکیت (سند فاکتور خارجی)؛ خالی = هنوز فاکتور نشده و سند ندارد.</summary>
    public DateOnly? InvoiceDate { get; private set; }
    public decimal? ExchangeRate { get; private set; }
    /// <summary>جمع ارزی کالاها.</summary>
    public decimal Amount { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyList<ImportLine> Lines => _lines.AsReadOnly();

    public bool IsInvoiced => InvoiceDate is not null;
    /// <summary>بهای ریالی کالا با نرخ فاکتور.</summary>
    public decimal Rials => ExchangeRate is { } r ? TradeMath.Rial(Amount * r) : 0;

    public void SetHeader(DateOnly date, int supplierId, short currencyId, long? orderId, string? registrationNo, string? incoterm, string? invoiceNo, DateOnly? invoiceDate, decimal? rate, string? description)
    {
        if (supplierId <= 0) throw new DomainException("فروشنده الزامی است.");
        if (currencyId <= 0) throw new DomainException("ارز پرونده را انتخاب کنید.");
        if (invoiceDate is null != (rate is null)) throw new DomainException("تاریخ فاکتور خارجی و نرخ ارز با هم لازم‌اند؛ تا فاکتور نیامده هر دو را خالی بگذارید.");
        if (rate <= 0) throw new DomainException("نرخ ارز باید بزرگتر از صفر باشد.");
        (DocDate, SupplierId, CurrencyId, OrderId, InvoiceDate, ExchangeRate) = (date, supplierId, currencyId, orderId, invoiceDate, rate is { } r ? Math.Round(r, 6) : null);
        RegistrationNo = OrderText.Optional(registrationNo, "شماره ثبت سفارش", 50);
        Incoterm = OrderText.Optional(incoterm, "شرایط تحویل", 20);
        InvoiceNo = OrderText.Optional(invoiceNo, "شماره فاکتور خارجی", 50);
        Description = OrderText.Optional(description, "شرح", 500);
    }

    public void ClearLines() => _lines.Clear();

    public void SetLines(IReadOnlyList<ImportLineInput> lines)
    {
        if (lines.Count == 0) throw new DomainException("حداقل یک ردیف کالا لازم است.");
        if (lines.Count > 500) throw new DomainException("تعداد ردیف‌ها بیش از حد مجاز است.");
        _lines.Clear();
        short row = 0;
        foreach (var l in lines)
        {
            row++;
            if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
            if (l.Quantity <= 0) throw new DomainException($"ردیف {row}: مقدار باید بزرگتر از صفر باشد.");
            if (l.UnitPrice <= 0) throw new DomainException($"ردیف {row}: فی ارزی را وارد کنید.");
            if (l.Weight < 0) throw new DomainException($"ردیف {row}: وزن منفی نیست.");
            var amount = Math.Round(l.Quantity * l.UnitPrice, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0) throw new DomainException($"ردیف {row}: مبلغ ردیف صفر است.");
            _lines.Add(new ImportLine(row, l.ItemId, Math.Round(l.Quantity, 6), Math.Round(l.UnitPrice, 6), amount, l.Weight is > 0 ? Math.Round(l.Weight.Value, 6) : null, OrderText.Optional(l.Description, $"شرح ردیف {row}", 500)));
        }
        Amount = _lines.Sum(l => l.Amount);
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

public class ImportLine
{
    private ImportLine() { } // EF

    internal ImportLine(short rowNo, int itemId, decimal quantity, decimal unitPrice, decimal amount, decimal? weight, string? description) =>
        (RowNo, ItemId, Quantity, UnitPrice, Amount, Weight, Description) = (rowNo, itemId, quantity, unitPrice, amount, weight, description);

    public long Id { get; private set; }
    public long FileId { get; private set; }
    public short RowNo { get; private set; }
    public int ItemId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Amount { get; private set; }
    public decimal? Weight { get; private set; }
    public string? Description { get; private set; }
}

/// <summary>نوع هزینه خرید خارجی (pur.ImportCostTypes): معین سفارشات خارجی و مبنای پیشنهادی سرشکن.</summary>
public class ImportCostType : Entity<short>
{
    private ImportCostType() { } // EF

    public ImportCostType(string title, int accountId, AllocationBasis basis) => Update(title, accountId, basis, true);

    public string Title { get; private set; } = null!;
    public int AccountId { get; private set; }
    public AllocationBasis Basis { get; private set; }
    public bool IsActive { get; private set; }

    public void Update(string title, int accountId, AllocationBasis basis, bool active)
    {
        if (!Enum.IsDefined(basis)) throw new DomainException("مبنای سرشکن معتبر نیست.");
        if (accountId <= 0) throw new DomainException("معین هزینه را انتخاب کنید.");
        Title = OrderText.Optional(title, "عنوان", 100) ?? throw new DomainException("عنوان نوع هزینه الزامی است.");
        (AccountId, Basis, IsActive) = (accountId, basis, active);
    }
}

/// <param name="Amount">ریال، بدون ارزش افزوده؛ برای هزینه ارزی از مبلغ و نرخ حساب می‌شود.</param>
public sealed record ImportCostInput(DateOnly Date, short TypeId, int SupplierId, PayableKind PayableKind, string? InvoiceNo, short? CurrencyId, decimal? CurrencyAmount, decimal? ExchangeRate, decimal Amount, decimal VatAmount, AllocationBasis Basis, string? Description);

/// <summary>یک هزینه پرونده (pur.ImportCosts): حمل، بیمه، گمرک، ...؛ بدهکار معین نوع هزینه با تفصیلی پرونده، بستانکار طرف حساب.</summary>
public class ImportCost : AggregateRoot<long>
{
    public const string DocType = "pur_import_cost";

    private ImportCost() { } // EF

    public ImportCost(int docNo, long fileId, int createdBy, DateTime nowUtc) => (DocNo, FileId, CreatedBy, CreatedAt) = (docNo, fileId, createdBy, nowUtc);

    public int DocNo { get; private set; }
    public long FileId { get; private set; }
    public DateOnly DocDate { get; private set; }
    public short TypeId { get; private set; }
    public int SupplierId { get; private set; }
    public PayableKind PayableKind { get; private set; }
    public string? InvoiceNo { get; private set; }
    public short? CurrencyId { get; private set; }
    public decimal? CurrencyAmount { get; private set; }
    public decimal? ExchangeRate { get; private set; }
    public decimal Amount { get; private set; }
    /// <summary>ارزش افزوده قابل استرداد؛ در بهای کالا نمی‌آید.</summary>
    public decimal VatAmount { get; private set; }
    public AllocationBasis Basis { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public void Set(ImportCostInput r, DateTime? updatedUtc)
    {
        if (r.TypeId <= 0) throw new DomainException("نوع هزینه را انتخاب کنید.");
        if (r.SupplierId <= 0) throw new DomainException("طرف حساب هزینه (گمرک، بیمه، شرکت حمل، ...) الزامی است.");
        if (!Enum.IsDefined(r.PayableKind)) throw new DomainException("طرف بستانکار معتبر نیست.");
        if (!Enum.IsDefined(r.Basis)) throw new DomainException("مبنای سرشکن معتبر نیست.");
        if (r.CurrencyId is not null)
        {
            if (r.CurrencyAmount is not > 0 || r.ExchangeRate is not > 0) throw new DomainException("مبلغ ارز و نرخ را وارد کنید.");
            if (r.VatAmount != 0) throw new DomainException("هزینه ارزی ارزش افزوده ندارد؛ ارزش افزوده گمرک را با هزینه ریالی گمرک ثبت کنید.");
            Amount = TradeMath.Rial(r.CurrencyAmount.Value * r.ExchangeRate.Value);
        }
        else Amount = TradeMath.Rial(r.Amount);
        VatAmount = TradeMath.Rial(r.VatAmount);
        if (Amount < 0 || VatAmount < 0) throw new DomainException("مبلغ هزینه منفی نیست.");
        if (Amount + VatAmount <= 0) throw new DomainException("مبلغ هزینه را وارد کنید.");
        (DocDate, TypeId, SupplierId, PayableKind, Basis, CurrencyId) = (r.Date, r.TypeId, r.SupplierId, r.PayableKind, r.Basis, r.CurrencyId);
        (CurrencyAmount, ExchangeRate) = r.CurrencyId is null ? ((decimal?)null, (decimal?)null) : (Math.Round(r.CurrencyAmount!.Value, 4), Math.Round(r.ExchangeRate!.Value, 6));
        InvoiceNo = OrderText.Optional(r.InvoiceNo, "شماره سند هزینه", 50);
        Description = OrderText.Optional(r.Description, "شرح", 500);
        UpdatedAt = updatedUtc;
    }
}

/// <summary>سرشکن بهای کالا و هزینه‌ها؛ جمع سهم‌ها همیشه دقیقاً مبلغ اصلی است.</summary>
public static class LandedCost
{
    /// <summary>تقسیم مبلغ ریالی به نسبت وزن‌ها، گرد به ریال؛ باقی‌مانده گرد کردن به بزرگ‌ترین سهم می‌رسد.</summary>
    public static decimal[] Split(decimal amount, IReadOnlyList<decimal> weights)
    {
        var total = weights.Sum();
        if (total <= 0) throw new DomainException("مبنای سرشکن صفر است.");
        var shares = weights.Select(w => TradeMath.Rial(amount * w / total)).ToArray();
        var largest = 0;
        for (var i = 1; i < weights.Count; i++) if (weights[i] > weights[largest]) largest = i;
        shares[largest] += amount - shares.Sum();
        return shares;
    }

    /// <summary>بهای تمام‌شده هر ردیف پرونده: سهم فاکتور خارجی به نسبت مبلغ ارزی + سهم هر هزینه با مبنای خودش.</summary>
    /// <param name="goods">بهای ریالی کل کالاها (مبلغ ارزی × نرخ).</param>
    public static decimal[] Lines(IReadOnlyList<(decimal Quantity, decimal Amount, decimal? Weight)> lines, decimal goods, IEnumerable<(decimal Amount, AllocationBasis Basis, string Title)> costs)
    {
        var values = lines.Select(l => l.Amount).ToList();
        var result = Split(goods, values);
        foreach (var c in costs.Where(c => c.Amount > 0))
        {
            if (c.Basis == AllocationBasis.Weight && lines.Any(l => l.Weight is not > 0)) throw new DomainException($"«{c.Title}» با وزن سرشکن می‌شود؛ وزن همه ردیف‌های کالا را وارد کنید یا مبنای آن هزینه را عوض کنید.");
            var shares = Split(c.Amount, c.Basis switch { AllocationBasis.Quantity => lines.Select(l => l.Quantity).ToList(), AllocationBasis.Weight => lines.Select(l => l.Weight!.Value).ToList(), _ => values });
            for (var i = 0; i < result.Length; i++) result[i] += shares[i];
        }
        return result;
    }
}
