using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Purchases.Domain;

/// <summary>سفارش خرید (pur.Orders): بدون سند حسابداری؛ با رسید خرید کامل می‌شود و فی فاکتور خرید از آن پیشنهاد می‌شود.</summary>
public class PurchaseOrder : TradeOrder<PurchaseOrderLine>
{
    private PurchaseOrder() { } // EF

    public PurchaseOrder(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt) = (docNo, createdBy, nowUtc);

    public int SupplierId { get; private set; }
    public int WarehouseId { get; private set; }
    public long? InquiryId { get; private set; }
    /// <summary>شماره پیش‌فاکتور فروشنده.</summary>
    public string? SupplierRef { get; private set; }

    /// <summary>سفارش خارجی: همه مبلغ‌ها به این ارز است؛ خالی = ریال. نرخ فقط برای معادل ریالی و پیشنهاد فی است.</summary>
    public short? CurrencyId { get; private set; }
    public decimal? ExchangeRate { get; private set; }
    protected override int Decimals => CurrencyId is null ? 0 : 2;

    /// <summary>پیش از ردیف‌ها، چون گرد کردن مبلغ‌ها به ارز بستگی دارد.</summary>
    public void SetCurrency(short? currencyId, decimal? rate)
    {
        if (currencyId is not null && rate is not > 0) throw new DomainException("نرخ ارز سفارش را وارد کنید.");
        (CurrencyId, ExchangeRate) = (currencyId, currencyId is null ? null : Math.Round(rate!.Value, 6));
    }

    public void SetHeader(DateOnly date, DateOnly? delivery, int supplierId, int warehouseId, long? inquiryId, string? supplierRef, string? description, string? terms)
    {
        if (supplierId <= 0) throw new DomainException("فروشنده الزامی است.");
        if (warehouseId <= 0) throw new DomainException("انبار تحویل الزامی است.");
        SetCommon(date, delivery, description, terms);
        (SupplierId, WarehouseId, InquiryId) = (supplierId, warehouseId, inquiryId);
        SupplierRef = OrderText.Optional(supplierRef, "شماره پیش‌فاکتور فروشنده", 50);
    }
}

public class PurchaseOrderLine : TradeOrderLine
{
    /// <summary>ردیف درخواست خریدی که با این ردیف تأمین می‌شود.</summary>
    public long? RequestLineId { get; private set; }

    protected override void Extra(OrderLineInput l) => RequestLineId = l.RequestLineId;
}

public sealed record RequestLineInput(long? Id, int ItemId, decimal Quantity, string? Description, PackInput? Pack = null);

/// <summary>درخواست خرید (pur.Requests): چه کالایی، چقدر و تا کی لازم است؛ با سفارش خرید تأمین می‌شود.</summary>
public class PurchaseRequest : AggregateRoot<long>
{
    private readonly List<PurchaseRequestLine> _lines = [];

    private PurchaseRequest() { } // EF

    public PurchaseRequest(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt) = (docNo, createdBy, nowUtc);

    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    /// <summary>کارمند درخواست‌کننده (hr.Employees).</summary>
    public int? RequesterId { get; private set; }
    public int? CenterId { get; private set; }
    public DateOnly? NeededBy { get; private set; }
    public OrderStatus Status { get; private set; } = OrderStatus.Open;
    public string? Description { get; private set; }
    public string? CloseReason { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyList<PurchaseRequestLine> Lines => _lines.AsReadOnly();

    public void SetHeader(DateOnly date, int? requesterId, int? centerId, DateOnly? neededBy, string? description)
    {
        if (neededBy < date) throw new DomainException("تاریخ نیاز پیش از تاریخ درخواست است.");
        (DocDate, RequesterId, CenterId, NeededBy) = (date, requesterId, centerId, neededBy);
        Description = OrderText.Optional(description, "شرح", 500);
    }

    /// <param name="ordered">مقدار سفارش‌شده هر ردیف موجود.</param>
    /// <param name="linked">ردیف‌هایی که در استعلام یا سفارش آمده‌اند و حذف نمی‌شوند.</param>
    public void SetLines(IReadOnlyList<RequestLineInput> lines, IReadOnlyDictionary<long, decimal> ordered, IReadOnlySet<long> linked)
    {
        if (lines.Count == 0) throw new DomainException("حداقل یک ردیف کالا لازم است.");
        if (lines.Count > 500) throw new DomainException("تعداد ردیف‌ها بیش از حد مجاز است.");
        var kept = lines.Where(l => l.Id is not null).Select(l => l.Id!.Value).ToList();
        if (kept.Distinct().Count() != kept.Count || kept.Any(id => _lines.All(x => x.Id != id))) throw new DomainException("ردیف‌های درخواست با نسخه ذخیره‌شده نمی‌خواند؛ صفحه را تازه کنید.");
        foreach (var old in _lines.Where(x => !kept.Contains(x.Id)).ToList())
        {
            if (linked.Contains(old.Id)) throw new DomainException($"ردیف {old.RowNo} در استعلام یا سفارش خرید آمده است و حذف نمی‌شود.");
            _lines.RemoveAll(x => ReferenceEquals(x, old));
        }
        short row = 0;
        foreach (var l in lines)
        {
            row++;
            if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
            if (l.Quantity <= 0) throw new DomainException($"ردیف {row}: مقدار باید بزرگتر از صفر باشد.");
            var line = l.Id is long id ? _lines.First(x => x.Id == id) : null;
            if (line is not null)
            {
                if (l.ItemId != line.ItemId && linked.Contains(line.Id)) throw new DomainException($"ردیف {row} در استعلام یا سفارش خرید آمده است و کالایش عوض نمی‌شود.");
                if (ordered.GetValueOrDefault(line.Id) is > 0 and var o && l.Quantity < o) throw new DomainException($"ردیف {row}: {o:#,0.######} سفارش داده شده است و مقدار کمتر از آن نمی‌شود.");
            }
            if (line is null) _lines.Add(line = new PurchaseRequestLine());
            line.Set(row, l);
        }
    }

    public void Close(string? reason)
    {
        if (Status == OrderStatus.Closed) throw new DomainException("این درخواست قبلاً بسته شده است.");
        (Status, CloseReason) = (OrderStatus.Closed, OrderText.Optional(reason, "علت بستن", 300));
    }

    public void Reopen()
    {
        if (Status == OrderStatus.Open) throw new DomainException("این درخواست باز است.");
        (Status, CloseReason) = (OrderStatus.Open, null);
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

public class PurchaseRequestLine
{
    public long Id { get; private set; }
    public long RequestId { get; private set; }
    public short RowNo { get; private set; }
    public int ItemId { get; private set; }
    public decimal Quantity { get; private set; }
    public short? PackUnitId { get; private set; }
    public decimal? PackQuantity { get; private set; }
    public string? Description { get; private set; }

    internal void Set(short row, RequestLineInput l)
    {
        (RowNo, ItemId, Quantity, PackUnitId, PackQuantity) = (row, l.ItemId, Math.Round(l.Quantity, 6), l.Pack?.UnitId, l.Pack is { } p ? Math.Round(p.Quantity, 6) : null);
        Description = OrderText.Optional(l.Description, $"شرح ردیف {row}", 500);
    }
}

/// <param name="WinnerId">فروشنده انتخاب‌شده برای این ردیف؛ باید در استعلام قیمت داده باشد.</param>
public sealed record InquiryLineInput(int ItemId, decimal Quantity, long? RequestLineId, int? WinnerId, string? Description);

/// <param name="Prices">فی هر ردیف به ترتیب ردیف‌ها؛ خالی = قیمت نداده.</param>
public sealed record InquiryOfferInput(int SupplierId, short? DeliveryDays, string? PaymentTerms, string? Description, IReadOnlyList<decimal?> Prices);

/// <summary>استعلام قیمت (pur.Inquiries): چند کالا از چند فروشنده، جدول مقایسه و فروشنده انتخاب‌شده هر ردیف.</summary>
public class PurchaseInquiry : AggregateRoot<long>
{
    public const int MaxOffers = 12;

    private readonly List<InquiryLine> _lines = [];
    private readonly List<InquiryOffer> _offers = [];

    private PurchaseInquiry() { } // EF

    public PurchaseInquiry(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt) = (docNo, createdBy, nowUtc);

    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public DateOnly? Deadline { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyList<InquiryLine> Lines => _lines.AsReadOnly();
    public IReadOnlyList<InquiryOffer> Offers => _offers.AsReadOnly();

    public void SetHeader(DateOnly date, DateOnly? deadline, string? description)
    {
        if (deadline < date) throw new DomainException("مهلت جواب پیش از تاریخ استعلام است.");
        (DocDate, Deadline) = (date, deadline);
        Description = OrderText.Optional(description, "شرح", 500);
    }

    public void Clear()
    {
        _lines.Clear();
        _offers.Clear();
    }

    public void SetContent(IReadOnlyList<InquiryLineInput> lines, IReadOnlyList<InquiryOfferInput> offers)
    {
        if (lines.Count == 0) throw new DomainException("حداقل یک ردیف کالا لازم است.");
        if (lines.Count > 200) throw new DomainException("استعلام حداکثر ۲۰۰ ردیف دارد.");
        if (offers.Count > MaxOffers) throw new DomainException($"استعلام حداکثر {MaxOffers} فروشنده دارد.");
        if (offers.GroupBy(o => o.SupplierId).Any(g => g.Count() > 1)) throw new DomainException("یک فروشنده دو بار آمده است.");
        Clear();
        short row = 0;
        foreach (var l in lines)
        {
            row++;
            if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
            if (l.Quantity <= 0) throw new DomainException($"ردیف {row}: مقدار باید بزرگتر از صفر باشد.");
            var index = row - 1;
            if (l.WinnerId is int w && offers.FirstOrDefault(o => o.SupplierId == w)?.Prices.ElementAtOrDefault(index) is not > 0)
                throw new DomainException($"ردیف {row}: فروشنده انتخاب‌شده برای این ردیف قیمت نداده است.");
            _lines.Add(new InquiryLine(row, l.ItemId, Math.Round(l.Quantity, 6), l.RequestLineId, l.WinnerId, OrderText.Optional(l.Description, $"شرح ردیف {row}", 500)));
        }
        foreach (var o in offers)
        {
            if (o.SupplierId <= 0) throw new DomainException("یکی از فروشنده‌ها انتخاب نشده است.");
            if (o.DeliveryDays is < 0 or > 1000) throw new DomainException("مدت تحویل باید بین ۰ و ۱۰۰۰ روز باشد.");
            if (o.Prices.Any(p => p < 0)) throw new DomainException("قیمت منفی نیست.");
            _offers.Add(new InquiryOffer(o.SupplierId, o.DeliveryDays, OrderText.Optional(o.PaymentTerms, "شرایط پرداخت", 200), OrderText.Optional(o.Description, "توضیح پیشنهاد", 500),
                o.Prices.Take(lines.Count).Select((p, i) => (Row: (short)(i + 1), Price: p)).Where(p => p.Price > 0).Select(p => new InquiryPrice(p.Row, Math.Round(p.Price!.Value, 4)))));
        }
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

public class InquiryLine
{
    private InquiryLine() { } // EF

    internal InquiryLine(short rowNo, int itemId, decimal quantity, long? requestLineId, int? winnerId, string? description) =>
        (RowNo, ItemId, Quantity, RequestLineId, WinnerId, Description) = (rowNo, itemId, quantity, requestLineId, winnerId, description);

    public long Id { get; private set; }
    public long InquiryId { get; private set; }
    public short RowNo { get; private set; }
    public int ItemId { get; private set; }
    public decimal Quantity { get; private set; }
    public long? RequestLineId { get; private set; }
    public int? WinnerId { get; private set; }
    public string? Description { get; private set; }
}

public class InquiryOffer
{
    private readonly List<InquiryPrice> _prices = [];

    private InquiryOffer() { } // EF

    internal InquiryOffer(int supplierId, short? deliveryDays, string? paymentTerms, string? description, IEnumerable<InquiryPrice> prices)
    {
        (SupplierId, DeliveryDays, PaymentTerms, Description) = (supplierId, deliveryDays, paymentTerms, description);
        _prices.AddRange(prices);
    }

    public long Id { get; private set; }
    public long InquiryId { get; private set; }
    public int SupplierId { get; private set; }
    public short? DeliveryDays { get; private set; }
    public string? PaymentTerms { get; private set; }
    public string? Description { get; private set; }
    public IReadOnlyList<InquiryPrice> Prices => _prices.AsReadOnly();
}

public class InquiryPrice
{
    private InquiryPrice() { } // EF

    internal InquiryPrice(short lineRowNo, decimal unitPrice) => (LineRowNo, UnitPrice) = (lineRowNo, unitPrice);

    public long Id { get; private set; }
    public long OfferId { get; private set; }
    public short LineRowNo { get; private set; }
    public decimal UnitPrice { get; private set; }
}
