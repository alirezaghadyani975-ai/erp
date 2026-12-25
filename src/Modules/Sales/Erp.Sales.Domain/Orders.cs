using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Sales.Domain;

/// <summary>
/// سفارش فروش (sls.Orders): تعهد تحویل به مشتری، بدون سند حسابداری. با <see cref="Reserve"/> مانده‌اش در انبار سفارش رزرو است؛
/// با حواله فروش تحویل و بعد فاکتور می‌شود. خدمت حواله ندارد و مستقیم فاکتور می‌شود.
/// </summary>
public class SalesOrder : TradeOrder<SalesOrderLine>
{
    private SalesOrder() { } // EF

    public SalesOrder(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt) = (docNo, createdBy, nowUtc);

    public int CustomerId { get; private set; }
    /// <summary>انباری که از آن تحویل و در آن رزرو می‌شود؛ فقط سفارش بی‌کالا ندارد.</summary>
    public int? WarehouseId { get; private set; }
    public long? QuoteId { get; private set; }
    public string? CustomerRef { get; private set; }
    public bool Reserve { get; private set; } = true;

    public void SetHeader(DateOnly date, DateOnly? delivery, int customerId, int? warehouseId, long? quoteId, string? customerRef, bool reserve, string? description, string? terms)
    {
        if (customerId <= 0) throw new DomainException("مشتری الزامی است.");
        SetCommon(date, delivery, description, terms);
        (CustomerId, WarehouseId, QuoteId, Reserve) = (customerId, warehouseId, quoteId, reserve);
        CustomerRef = OrderText.Optional(customerRef, "شماره سفارش مشتری", 50);
    }
}

public class SalesOrderLine : TradeOrderLine;
