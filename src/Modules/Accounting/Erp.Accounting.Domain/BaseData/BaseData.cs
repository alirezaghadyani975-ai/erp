using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Accounting.Domain.BaseData;

// داده‌های پایه مشترک (schema: base). شخص در Person.cs است.

/// <summary>ارز (base.Currencies). ارز پایه مبنای مبالغ بدهکار/بستانکار سند است.</summary>
public class Currency : Entity<short>
{
    private Currency() { } // EF

    public Currency(string code, string title, byte decimals)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length != 3 || !code.All(char.IsAsciiLetterUpper)) throw new DomainException("کد ارز سه حرف لاتین است (مثل USD).");
        Code = code;
        Update(title, decimals, true);
    }

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public byte DecimalPlaces { get; private set; }
    public bool IsBase { get; private set; }
    public bool IsActive { get; private set; }

    public void Update(string title, byte decimals, bool active)
    {
        if (IsBase) throw new DomainException("ریال ارز پایه برنامه است و تغییر نمی‌کند.");
        var t = PersianText.NormalizeOrNull(title) ?? throw new DomainException("نام ارز الزامی است.");
        if (t.Length > 50) throw new DomainException("نام ارز حداکثر ۵۰ نویسه است.");
        if (decimals > 4) throw new DomainException("تعداد رقم اعشار ارز حداکثر ۴ است.");
        (Title, DecimalPlaces, IsActive) = (t, decimals, active);
    }
}

/// <summary>نرخ یک روز ارز (base.CurrencyRates): ریال برای یک واحد. فقط پیشنهاد فرم‌هاست.</summary>
public class CurrencyRate : Entity<int>
{
    private CurrencyRate() { } // EF

    public CurrencyRate(short currencyId, DateOnly date, decimal rate, string? note)
    {
        (CurrencyId, RateDate) = (currencyId, date);
        Set(rate, note);
    }

    public short CurrencyId { get; private set; }
    public DateOnly RateDate { get; private set; }
    public decimal Rate { get; private set; }
    public string? Note { get; private set; }

    public void Set(decimal rate, string? note)
    {
        if (rate <= 0) throw new DomainException("نرخ ارز باید بزرگتر از صفر باشد.");
        Rate = Math.Round(rate, 6);
        Note = PersianText.NormalizeOrNull(note) is { } n ? n.Length <= 200 ? n : throw new DomainException("توضیح نرخ حداکثر ۲۰۰ نویسه است.") : null;
    }
}

/// <summary>یک بار تسعیر مانده‌های ارزی (fin.Revaluations)؛ ردیف‌ها در سند خودش هستند.</summary>
public class Revaluation : AggregateRoot<int>
{
    public const string Module = "currency";
    public const string DocType = "fx_revaluation";

    private readonly List<RevaluationRate> _rates = [];

    private Revaluation() { } // EF

    public Revaluation(int docNo, DateOnly date, string? description, IEnumerable<(short CurrencyId, decimal Rate)> rates, int createdBy, DateTime nowUtc)
    {
        (DocNo, RunDate, CreatedBy, CreatedAt) = (docNo, date, createdBy, nowUtc);
        Description = PersianText.NormalizeOrNull(description) is { } d ? d.Length <= 500 ? d : throw new DomainException("شرح حداکثر ۵۰۰ نویسه است.") : null;
        _rates.AddRange(rates.Select(r => new RevaluationRate(r.CurrencyId, r.Rate)));
    }

    public int DocNo { get; private set; }
    public DateOnly RunDate { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public IReadOnlyList<RevaluationRate> Rates => _rates.AsReadOnly();
}

public class RevaluationRate
{
    private RevaluationRate() { } // EF

    internal RevaluationRate(short currencyId, decimal rate) => (CurrencyId, Rate) = (currencyId, rate);

    public int RevaluationId { get; private set; }
    public short CurrencyId { get; private set; }
    public decimal Rate { get; private set; }
}

/// <summary>واحد سنجش (base.Units).</summary>
public class Unit : Entity<short>
{
    private Unit() { } // EF
    public string Title { get; private set; } = null!;
    public bool IsActive { get; private set; }
}
