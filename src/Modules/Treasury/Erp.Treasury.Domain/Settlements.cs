using Erp.SharedKernel.Domain;

namespace Erp.Treasury.Domain;

/// <summary>فرمی که فاکتور را تسویه می‌کند.</summary>
public enum SettlementSource : byte
{
    Receipt = 1,
    Payment = 2
}

/// <summary>
/// سهم یک فاکتور از یک دریافت یا پرداخت (trs.InvoiceSettlements). سند حسابداری ندارد: طلب با خود دریافت کم شده و این فقط می‌گوید
/// بابت کدام فاکتور بوده است. در تاریخچه همان دریافت یا پرداخت دیده می‌شود.
/// </summary>
public class InvoiceSettlement : Entity<long>, IAttachedTo
{
    private InvoiceSettlement() { } // EF

    public InvoiceSettlement(SettlementSource sourceKind, long sourceId, byte invoiceKind, long invoiceId, decimal amount, int createdBy, DateTime nowUtc)
    {
        (SourceKind, SourceId, InvoiceKind, InvoiceId, CreatedBy, CreatedAt) = (sourceKind, sourceId, invoiceKind, invoiceId, createdBy, nowUtc);
        SetAmount(amount);
    }

    public SettlementSource SourceKind { get; private set; }
    public long SourceId { get; private set; }
    /// <summary>1 فروش، 2 خرید، 3 شناسایی هزینه، 4 خرید دارایی، 5 فروش دارایی (InvoiceKind در قرارداد).</summary>
    public byte InvoiceKind { get; private set; }
    public long InvoiceId { get; private set; }
    public decimal Amount { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public void SetAmount(decimal amount) =>
        Amount = amount > 0 ? Math.Round(amount, 4) : throw new DomainException("مبلغ تسویه باید بزرگتر از صفر باشد.");

    string IAttachedTo.EntityName => SourceKind == SettlementSource.Receipt ? nameof(Receipt) : nameof(Payment);
    long IAttachedTo.EntityId => SourceId;
}

/// <summary>تقسیم خودکار مبلغ بین فاکتورهای باز، از قدیمی‌ترین.</summary>
public static class SettlementSplit
{
    /// <summary>خروجی هم‌ترتیب با remaining؛ جمعش حداکثر amount است.</summary>
    public static List<decimal> OldestFirst(decimal amount, IEnumerable<decimal> remaining)
    {
        var result = new List<decimal>();
        foreach (var r in remaining)
        {
            var take = Math.Max(0, Math.Min(amount, r));
            result.Add(take);
            amount -= take;
        }
        return result;
    }
}
