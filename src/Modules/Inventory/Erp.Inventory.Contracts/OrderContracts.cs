using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Inventory.Contracts;

/// <summary>وضعیت سفارش فروش، سفارش خرید و درخواست خرید. «کامل شده» ذخیره نمی‌شود و از مانده ردیف‌ها معلوم است.</summary>
public enum OrderStatus : byte
{
    Open = 1,
    /// <summary>باقی‌مانده دیگر انجام نمی‌شود.</summary>
    Closed = 2
}

/// <summary>مقداری که کاربر با واحد فرعی نوشته (۱۰ کارتن)؛ مقدار ردیف همیشه به واحد اصلی است.</summary>
public sealed record PackInput(short UnitId, decimal Quantity);

/// <param name="Id">ردیف موجود؛ خالی = ردیف تازه.</param>
/// <param name="RequestLineId">سفارش خرید: ردیف درخواستی که با این ردیف تأمین می‌شود.</param>
public sealed record OrderLineInput(long? Id, int ItemId, decimal Quantity, decimal UnitPrice, decimal Discount, decimal VatAmount, string? Description, PackInput? Pack = null, long? RequestLineId = null);

/// <summary>کنترل واحد فرعی کالاها (پیاده‌سازی در انبار).</summary>
public interface IItemPacks
{
    /// <summary>واحد فرعی هر ردیف مال همان کالا باشد و با ضریبش همان مقدار واحد اصلی را بدهد؛ وگرنه DomainException با شماره ردیف.</summary>
    Task DemandAsync(IReadOnlyList<(int ItemId, decimal Quantity, PackInput? Pack)> lines, CancellationToken ct);
}

/// <summary>ردیف سفارش با مبلغ (مشترک سفارش فروش و خرید).</summary>
public abstract class TradeOrderLine
{
    public long Id { get; private set; }
    public long OrderId { get; private set; }
    public short RowNo { get; private set; }
    public int ItemId { get; private set; }
    public decimal Quantity { get; private set; }
    public short? PackUnitId { get; private set; }
    public decimal? PackQuantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    /// <summary>مبلغ پس از تخفیف.</summary>
    public decimal Amount { get; private set; }
    public decimal VatAmount { get; private set; }
    public string? Description { get; private set; }

    /// <param name="decimals">رقم اعشار مبلغ: ریال ۰، سفارش ارزی ۲.</param>
    internal void Set(short row, OrderLineInput l, int decimals)
    {
        if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
        if (l.Quantity <= 0) throw new DomainException($"ردیف {row}: مقدار باید بزرگتر از صفر باشد.");
        if (l.UnitPrice < 0) throw new DomainException($"ردیف {row}: فی منفی نیست.");
        if (l.Discount < 0 || l.VatAmount < 0) throw new DomainException($"ردیف {row}: تخفیف و ارزش افزوده منفی نیست.");
        var gross = Math.Round(l.Quantity * l.UnitPrice, decimals, MidpointRounding.AwayFromZero);
        var discount = Math.Round(l.Discount, decimals, MidpointRounding.AwayFromZero);
        if (discount > gross) throw new DomainException($"ردیف {row}: تخفیف از مبلغ ردیف بیشتر است.");
        (RowNo, ItemId, Quantity, UnitPrice, Discount, Amount, VatAmount) = (row, l.ItemId, Math.Round(l.Quantity, 6), Math.Round(l.UnitPrice, 4), discount, gross - discount, TradeMath.Rial(l.VatAmount));
        (PackUnitId, PackQuantity) = (l.Pack?.UnitId, l.Pack is { } p ? Math.Round(p.Quantity, 6) : null);
        Description = OrderText.Optional(l.Description, $"شرح ردیف {row}", 500);
        Extra(l);
    }

    protected virtual void Extra(OrderLineInput l) { }
}

/// <summary>سفارش با ردیف‌های مبلغ‌دار: بدون سند حسابداری؛ ردیفی که بخشی از آن تحویل شده حذف یا کمتر از تحویل‌شده نمی‌شود.</summary>
public abstract class TradeOrder<TLine> : AggregateRoot<long> where TLine : TradeOrderLine, new()
{
    // protected تا EF از راه نوع مشتق پیدایش کند
    protected readonly List<TLine> _lines = [];

    public int DocNo { get; protected set; }
    public DateOnly DocDate { get; protected set; }
    public DateOnly? DeliveryDate { get; protected set; }
    public OrderStatus Status { get; private set; } = OrderStatus.Open;
    public decimal GrossAmount { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal VatAmount { get; private set; }
    public string? Description { get; protected set; }
    public string? Terms { get; protected set; }
    public string? CloseReason { get; private set; }
    public int CreatedBy { get; protected set; }
    public DateTime CreatedAt { get; protected set; }
    public DateTime? UpdatedAt { get; private set; }

    public IReadOnlyList<TLine> Lines => _lines.AsReadOnly();
    public decimal Total => GrossAmount - DiscountAmount + VatAmount;
    protected virtual int Decimals => 0;

    protected void SetCommon(DateOnly date, DateOnly? delivery, string? description, string? terms)
    {
        if (delivery < date) throw new DomainException("تاریخ تحویل پیش از تاریخ سفارش است.");
        (DocDate, DeliveryDate) = (date, delivery);
        Description = OrderText.Optional(description, "شرح", 500);
        Terms = OrderText.Optional(terms, "شرایط", 1000);
    }

    /// <summary>ردیف‌های موجود سر جا به‌روز می‌شوند (رسید و حواله به آن‌ها وصل است).</summary>
    /// <param name="done">مقدار تحویل‌شده هر ردیف موجود.</param>
    public void SetLines(IReadOnlyList<OrderLineInput> lines, IReadOnlyDictionary<long, decimal> done)
    {
        if (lines.Count == 0) throw new DomainException("حداقل یک ردیف کالا یا خدمت لازم است.");
        if (lines.Count > 500) throw new DomainException("تعداد ردیف‌ها بیش از حد مجاز است.");
        var kept = lines.Where(l => l.Id is not null).Select(l => l.Id!.Value).ToList();
        if (kept.Distinct().Count() != kept.Count || kept.Any(id => _lines.All(x => x.Id != id))) throw new DomainException("ردیف‌های سفارش با نسخه ذخیره‌شده نمی‌خواند؛ صفحه را تازه کنید.");
        foreach (var old in _lines.Where(x => !kept.Contains(x.Id)).ToList())
        {
            if (done.GetValueOrDefault(old.Id) > 0) throw new DomainException($"ردیف {old.RowNo} تحویل شده است و حذف نمی‌شود.");
            _lines.RemoveAll(x => ReferenceEquals(x, old));
        }
        short row = 0;
        foreach (var l in lines)
        {
            row++;
            var line = l.Id is long id ? _lines.First(x => x.Id == id) : null;
            if (line is not null && done.GetValueOrDefault(line.Id) is > 0 and var d)
            {
                if (l.ItemId != line.ItemId) throw new DomainException($"ردیف {row}: از این ردیف {d:#,0.######} تحویل شده است و کالایش عوض نمی‌شود.");
                if (l.Quantity < d) throw new DomainException($"ردیف {row}: {d:#,0.######} تحویل شده است و مقدار کمتر از آن نمی‌شود.");
            }
            if (line is null) _lines.Add(line = new TLine());
            line.Set(row, l, Decimals);
        }
        GrossAmount = _lines.Sum(l => l.Amount + l.Discount);
        DiscountAmount = _lines.Sum(l => l.Discount);
        VatAmount = _lines.Sum(l => l.VatAmount);
    }

    /// <summary>باقی‌مانده دیگر تحویل نمی‌شود؛ رزرو و «در راه» آن هم برداشته می‌شود.</summary>
    public void Close(string? reason)
    {
        if (Status == OrderStatus.Closed) throw new DomainException("این سفارش قبلاً بسته شده است.");
        (Status, CloseReason) = (OrderStatus.Closed, OrderText.Optional(reason, "علت بستن", 300));
    }

    public void Reopen()
    {
        if (Status == OrderStatus.Open) throw new DomainException("این سفارش باز است.");
        (Status, CloseReason) = (OrderStatus.Open, null);
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

public static class OrderText
{
    public static string? Optional(string? value, string label, int max)
    {
        var v = PersianText.NormalizeOrNull(value);
        return v is null || v.Length <= max ? v : throw new DomainException($"{label} حداکثر {max} نویسه است.");
    }
}

/// <summary>نگاشت فقط‌خواندنی مانده هر ردیف سفارش (sls.vOrderProgress و pur.vOrderProgress).</summary>
public abstract class OrderLineRef
{
    public long LineId { get; init; }
    public long OrderId { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public int PartyId { get; init; }
    public int? WarehouseId { get; init; }
    public OrderStatus Status { get; init; }
    public bool Reserve { get; init; }
    public DateOnly? DeliveryDate { get; init; }
    public short RowNo { get; init; }
    public int ItemId { get; init; }
    public bool IsGoods { get; init; }
    public decimal Quantity { get; init; }
    /// <summary>تحویل‌شده (کالا با حواله یا رسید، خدمت با فاکتور).</summary>
    public decimal Done { get; init; }
    /// <summary>صفر برای سفارش بسته یا ردیف کامل.</summary>
    public decimal Remaining { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal Discount { get; init; }
    public long? RequestLineId { get; init; }
}

public sealed class SalesOrderLineRef : OrderLineRef
{
    public const string Sql = "SELECT LineId, OrderId, DocNo, DocDate, PartyId, WarehouseId, [Status], Reserve, DeliveryDate, RowNo, ItemId, IsGoods, Quantity, Done, Remaining, UnitPrice, Discount, CAST(NULL AS BIGINT) AS RequestLineId FROM sls.vOrderProgress";
}

public sealed class PurchaseOrderLineRef : OrderLineRef
{
    public const string Sql = "SELECT LineId, OrderId, DocNo, DocDate, PartyId, WarehouseId, [Status], CAST(0 AS BIT) AS Reserve, DeliveryDate, RowNo, ItemId, CAST(1 AS BIT) AS IsGoods, Quantity, Done, Remaining, UnitPrice, Discount, RequestLineId FROM pur.vOrderProgress";
}

/// <summary>پیشرفت یک سفارش برای نمایش.</summary>
public enum OrderProgress : byte { None = 0, Partial = 1, Done = 2, Closed = 3 }

public static class OrderProgresses
{
    public static OrderProgress Of(OrderStatus status, IReadOnlyCollection<(decimal Quantity, decimal Done)> lines) =>
        lines.Count > 0 && lines.All(l => l.Done >= l.Quantity) ? OrderProgress.Done : status == OrderStatus.Closed ? OrderProgress.Closed : lines.Any(l => l.Done > 0) ? OrderProgress.Partial : OrderProgress.None;
}
