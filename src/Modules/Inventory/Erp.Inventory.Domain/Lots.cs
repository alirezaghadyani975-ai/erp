using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Inventory.Domain;

/// <summary>سری ساخت یک کالا (inv.Lots). بها به سری ربط ندارد؛ سری فقط مقدار، انقضا و مسیر کالا را دنبال می‌کند.</summary>
public class Lot : AggregateRoot<int>
{
    public const string LegacyNo = "پیش از رهگیری";

    private Lot() { } // EF

    public Lot(int itemId, string? lotNo, DateOnly? production, DateOnly? expiry, LotStatus status, int createdBy, DateTime nowUtc)
    {
        (ItemId, CreatedBy, CreatedAt) = (itemId, createdBy, nowUtc);
        Update(lotNo, production, expiry, status, null);
    }

    /// <summary>موجودی و گردش پیش از روشن شدن رهگیری، در یک سری بی‌انقضا.</summary>
    public static Lot Legacy(int itemId, int createdBy, DateTime nowUtc) => new(itemId, LegacyNo, null, null, LotStatus.Free, createdBy, nowUtc) { IsLegacy = true };

    public int ItemId { get; private set; }
    public string LotNo { get; private set; } = null!;
    public DateOnly? ProductionDate { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public LotStatus Status { get; private set; }
    public bool IsLegacy { get; private set; }
    public string? Note { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public void Update(string? lotNo, DateOnly? production, DateOnly? expiry, LotStatus status, string? note)
    {
        if (!Enum.IsDefined(status)) throw new DomainException("وضعیت سری معتبر نیست.");
        LotNo = Texts.Required(lotNo, "شماره سری ساخت", 50);
        SetDates(production, expiry);
        (Status, Note) = (status, Texts.Optional(note, "توضیح", 200));
    }

    public void SetDates(DateOnly? production, DateOnly? expiry)
    {
        if (expiry < production) throw new DomainException($"سری «{LotNo}»: تاریخ انقضا پیش از تاریخ تولید است.");
        (ProductionDate, ExpiryDate) = (production, expiry);
    }

    public bool IsExpiredOn(DateOnly date) => ExpiryDate < date;
}

/// <summary>سهم یک سری از ردیف سند انبار (inv.StockLineLots).</summary>
public class StockLineLot
{
    private StockLineLot() { } // EF

    internal StockLineLot(int lotId, decimal quantity) => (LotId, Quantity) = (lotId, quantity);

    public long LineId { get; private set; }
    public int LotId { get; private set; }
    public decimal Quantity { get; private set; }
}

public sealed record LotQuantity(int LotId, decimal Quantity);
