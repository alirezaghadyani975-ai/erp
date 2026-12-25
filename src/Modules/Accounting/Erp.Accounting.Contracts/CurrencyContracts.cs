namespace Erp.Accounting.Contracts;

public sealed record CurrencyInfo(short Id, string Code, string Title, byte DecimalPlaces, bool IsActive);

/// <summary>مانده یک طرف حساب به یک ارز.</summary>
/// <param name="Amount">مانده ارزی بدهکار (منفی = بستانکار).</param>
/// <param name="Rials">مانده ریالی همان ردیف‌ها.</param>
public sealed record CurrencyBalance(decimal Amount, decimal Rials);

/// <param name="Amount">مانده ارزی بدهکار (منفی = بدهی ما).</param>
/// <param name="LastDate">تاریخ آخرین ردیف بستانکار (آخرین بدهی تازه)؛ بی بستانکار = آخرین ردیف.</param>
public sealed record PartyCurrencyBalance(int PersonId, short CurrencyId, decimal Amount, decimal Rials, DateOnly LastDate);

/// <summary>ارزها، نرخ روز و مانده ارزی برای خزانه‌داری و خرید؛ پیاده‌سازی در حسابداری (بدون مجوز؛ فرم خودش کنترل می‌کند).</summary>
public interface ICurrencies
{
    /// <summary>ارزهای غیر ریالی.</summary>
    Task<IReadOnlyList<CurrencyInfo>> ListAsync(CancellationToken ct);

    /// <summary>ارز فعال؛ پیدا نشد یا غیرفعال = DomainException.</summary>
    /// <param name="allowInactive">فرم موجودی که ارزش بعداً غیرفعال شده است.</param>
    Task<CurrencyInfo> DemandAsync(short id, bool allowInactive, CancellationToken ct);

    /// <summary>آخرین نرخ ثبت‌شده تا این تاریخ.</summary>
    Task<decimal?> RateAsync(short currencyId, DateOnly date, CancellationToken ct);

    /// <summary>مانده ارزی یک شخص در یک معین تا تاریخ، از سندهای موقت و دائم.</summary>
    Task<CurrencyBalance> PersonBalanceAsync(int personId, int accountId, short currencyId, DateOnly asOf, CancellationToken ct);

    /// <summary>مانده ارزی همه طرف حساب‌ها، جمع همه معین‌ها (پیش‌پرداخت ارزی از بدهی کم می‌شود)؛ مانده صفر نمی‌آید.</summary>
    Task<IReadOnlyList<PartyCurrencyBalance>> PartyBalancesAsync(DateOnly asOf, CancellationToken ct);
}

/// <summary>تفصیلی پرونده‌های خرید خارجی در گروه «اعتبارات اسنادی»؛ پیاده‌سازی در حسابداری.</summary>
public interface IImportDetailLinks
{
    Task<string> SyncAsync(long fileId, string title, CancellationToken ct);
    Task DeleteAsync(long fileId, CancellationToken ct);
}

public static class CurrencyMath
{
    /// <summary>معادل ریالی، گرد به ریال.</summary>
    public static decimal Rials(decimal amount, decimal rate) => Math.Round(amount * rate, 0, MidpointRounding.AwayFromZero);
}
