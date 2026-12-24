using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Assets.Domain;

public enum DepreciationMethod : byte
{
    None = 0,          // بدون استهلاک (زمین)
    StraightLine = 1,  // خط مستقیم (عمر مفید)
    Declining = 2,     // نزولی (نرخ سالانه روی ارزش دفتری اول سال)
    Immediate = 3      // زیر حد نصاب: همه بها در همان ماه بهره‌برداری
}

public enum AssetStatus : byte
{
    InUse = 1,
    Out = 2,
    /// <summary>خریداری‌شده از رسید انبار و هنوز تحویل‌نشده؛ استهلاک ندارد.</summary>
    InStock = 3
}

public enum AssetDocKind : byte
{
    Acquire = 1,   // تحصیل
    Improve = 2,   // مخارج بعدی (افزایش بهای دارایی)
    Move = 3,      // جابه‌جایی مرکز، محل یا تحویل‌گیرنده
    Sale = 4,      // فروش
    Scrap = 5,     // کنارگذاری بدون فروش (اسقاط، سرقت، اهدا)
    Returned = 6   // برگشت به فروشنده از انبار (فقط از برگشت از خرید)
}

/// <summary>بهای دارایی از کجا آمده؛ فقط «نسیه» و «در جریان تکمیل» سند خودکار دارند.</summary>
public enum AssetFunding : byte
{
    Opening = 1,      // اول دوره (در سند افتتاحیه است)
    Supplier = 2,     // نسیه از فروشنده
    InProgress = 3,   // انتقال از دارایی در جریان تکمیل
    Manual = 4,       // سندش دستی ثبت شده
    PurchaseInvoice = 5 // رسید انبار و فاکتور خرید؛ سندش سند همان فاکتور است
}

/// <summary>نوع دارایی (ast.AssetGroups): معین‌ها، عامل استهلاک و روش پیشنهادی.</summary>
public class AssetGroup : AggregateRoot<int>
{
    private AssetGroup() { } // EF

    public AssetGroup(string title, int assetAccountId, int? accumulatedAccountId, int? costFactorId, bool isIntangible,
        DepreciationMethod method, int? lifeMonths, decimal? annualRate, int? expenseAccountId = null, string? rateNote = null) =>
        Update(title, assetAccountId, accumulatedAccountId, costFactorId, isIntangible, method, lifeMonths, annualRate, true, expenseAccountId, rateNote);

    public string Title { get; private set; } = null!;
    public int AssetAccountId { get; private set; }
    public int? AccumulatedAccountId { get; private set; }
    public int? CostFactorId { get; private set; }
    /// <summary>معین هزینه استهلاک؛ خالی = معین استهلاک وظیفه مرکز هزینه دارایی.</summary>
    public int? ExpenseAccountId { get; private set; }
    public bool IsIntangible { get; private set; }
    public DepreciationMethod Method { get; private set; }
    public int? LifeMonths { get; private set; }
    public decimal? AnnualRate { get; private set; }
    /// <summary>مبنای عمر یا نرخ پیشنهادی (مثلاً ردیف جدول ماده ۱۴۹)؛ در کارت دارایی نشان داده می‌شود.</summary>
    public string? RateNote { get; private set; }
    public bool IsActive { get; private set; } = true;

    public void Update(string title, int assetAccountId, int? accumulatedAccountId, int? costFactorId, bool isIntangible,
        DepreciationMethod method, int? lifeMonths, decimal? annualRate, bool isActive, int? expenseAccountId = null, string? rateNote = null)
    {
        Title = AssetText.Required(title, "عنوان نوع دارایی", 100);
        if (assetAccountId <= 0) throw new DomainException("معین دارایی الزامی است.");
        if (!Enum.IsDefined(method)) throw new DomainException("روش استهلاک معتبر نیست.");
        if (method != DepreciationMethod.None && (accumulatedAccountId is not > 0 || costFactorId is not > 0))
            throw new DomainException("نوع استهلاک‌پذیر معین استهلاک انباشته و عامل هزینه استهلاک لازم دارد.");
        if (accumulatedAccountId == assetAccountId) throw new DomainException("معین استهلاک انباشته باید با معین دارایی فرق داشته باشد.");
        Asset.CheckRates(lifeMonths, annualRate);
        (AssetAccountId, IsIntangible, Method, IsActive) = (assetAccountId, isIntangible, method, isActive);
        var depreciable = method != DepreciationMethod.None;
        (AccumulatedAccountId, CostFactorId, ExpenseAccountId) = depreciable ? (accumulatedAccountId, costFactorId, expenseAccountId is > 0 ? expenseAccountId : null) : (null, null, null);
        // هر دو پیشنهاد می‌مانند تا اگر در کارت دارایی روش عوض شد، عمر یا نرخ همان روش بیاید
        (LifeMonths, AnnualRate) = depreciable ? (lifeMonths, annualRate) : (null, null);
        RateNote = AssetText.Optional(rateNote, "مبنای پیشنهاد", 300);
    }
}

/// <summary>حد نصاب یک سال (ast.SmallAssetLimits): دارایی ارزان‌تر از درصدی از نصاب معاملات کوچک، یک‌جا مستهلک می‌شود.</summary>
public class SmallAssetLimit
{
    private SmallAssetLimit() { } // EF

    public SmallAssetLimit(short persianYear, decimal tradeLimit, decimal percent)
    {
        if (persianYear is < 1300 or > 1500) throw new DomainException("سال حد نصاب معتبر نیست.");
        PersianYear = persianYear;
        Set(tradeLimit, percent);
    }

    public short PersianYear { get; private set; }
    public decimal TradeLimit { get; private set; }
    public decimal Percent { get; private set; }

    public decimal Limit => TradeLimit * Percent / 100;

    public void Set(decimal tradeLimit, decimal percent)
    {
        if (tradeLimit <= 0) throw new DomainException("نصاب معاملات کوچک باید بزرگتر از صفر باشد.");
        if (percent is <= 0 or > 100) throw new DomainException("درصد حد نصاب باید بین صفر تا ۱۰۰ باشد.");
        (TradeLimit, Percent) = (Math.Round(tradeLimit, 0), Math.Round(percent, 2));
    }
}

/// <summary>یک دارایی ثابت (پلاک)؛ بها، محل و خروجش از رویدادها (<see cref="AssetDoc"/>) می‌آید.</summary>
public class Asset : AggregateRoot<int>
{
    private Asset() { } // EF

    public Asset(string code, int createdBy, DateTime nowUtc) =>
        (Code, CreatedBy, CreatedAt) = (AssetText.Required(code, "شماره پلاک", 20), createdBy, nowUtc);

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public int GroupId { get; private set; }
    public DepreciationMethod Method { get; private set; }
    public int? LifeMonths { get; private set; }
    public decimal? AnnualRate { get; private set; }
    public decimal SalvageValue { get; private set; }
    public DateOnly? ServiceDate { get; private set; }
    public DateOnly? OpeningDate { get; private set; }
    public decimal OpeningAccumulated { get; private set; }
    public string? SerialNo { get; private set; }
    public string? Notes { get; private set; }
    public int? CenterId { get; private set; }
    public int? LocationId { get; private set; }
    public int? CustodianId { get; private set; }
    public AssetStatus Status { get; private set; } = AssetStatus.InUse;
    /// <summary>فاکتور خرید و ردیف رسیدی که کارت از آن صادر شده، و چندمین عدد همان ردیف.</summary>
    public long? PurchaseInvoiceId { get; private set; }
    public long? ReceiptLineId { get; private set; }
    public int? UnitNo { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public byte[] RowVer { get; private set; } = [];

    /// <summary>کارت صادرشده از فاکتور خرید: در انبار، با روش و عمر پیشنهادی نوع؛ تاریخ بهره‌برداری و محل هنگام تحویل می‌آید.</summary>
    public static Asset FromPurchase(string code, string title, AssetGroup type, DepreciationMethod method, long invoiceId, long receiptLineId, int unitNo, int createdBy, DateTime nowUtc)
    {
        var asset = new Asset(code, createdBy, nowUtc) { PurchaseInvoiceId = invoiceId, ReceiptLineId = receiptLineId, UnitNo = unitNo, GroupId = type.Id, Status = AssetStatus.InStock };
        asset.Describe(code, title, null, null);
        asset.Suggest(type, method);
        return asset;
    }

    /// <summary>تحویل از انبار: از این تاریخ در اختیار و مشمول استهلاک.</summary>
    /// <param name="invoiceDate">تاریخ فاکتور؛ تحویل ممکن است پیش از رسیدن فاکتور بوده باشد.</param>
    public void Deliver(DepreciationMethod method, int? lifeMonths, decimal? annualRate, decimal salvage, DateOnly date, DateOnly invoiceDate, decimal cost)
    {
        SetFinancials(GroupId, method, lifeMonths, annualRate, salvage, date < invoiceDate ? date : invoiceDate, date, null, 0, cost);
        Status = AssetStatus.InUse;
    }

    public void BackToStock(AssetGroup type)
    {
        var method = Method;
        (Status, ServiceDate, SalvageValue) = (AssetStatus.InStock, null, 0);
        Place(null, null, null);
        Suggest(type, method);
    }

    private void Suggest(AssetGroup type, DepreciationMethod method) =>
        (Method, LifeMonths, AnnualRate) = (method, method == DepreciationMethod.StraightLine ? type.LifeMonths : null, method == DepreciationMethod.Declining ? type.AnnualRate : null);

    /// <summary>مشخصاتی که همیشه قابل اصلاح است.</summary>
    public void Describe(string code, string title, string? serialNo, string? notes)
    {
        Code = AssetText.Required(code, "شماره پلاک", 20);
        Title = AssetText.Required(title, "عنوان دارایی", 200);
        SerialNo = AssetText.Optional(serialNo, "شماره سریال", 50);
        Notes = AssetText.Optional(notes, "توضیحات", 500);
    }

    /// <summary>مشخصات مالی؛ بعد از اولین استهلاک عوض نمی‌شود (سرویس کنترل می‌کند).</summary>
    /// <param name="cost">بهای تحصیل.</param>
    public void SetFinancials(int groupId, DepreciationMethod method, int? lifeMonths, decimal? annualRate, decimal salvage, DateOnly acquiredOn,
        DateOnly? serviceDate, DateOnly? openingDate, decimal openingAccumulated, decimal cost)
    {
        if (groupId <= 0) throw new DomainException("نوع دارایی الزامی است.");
        if (!Enum.IsDefined(method)) throw new DomainException("روش استهلاک معتبر نیست.");
        if (cost <= 0) throw new DomainException("بهای تحصیل باید بزرگتر از صفر باشد.");
        if (salvage < 0 || salvage >= cost) throw new DomainException("ارزش اسقاط باید از بهای تحصیل کمتر باشد.");
        CheckRates(lifeMonths, annualRate);
        if (method == DepreciationMethod.StraightLine && lifeMonths is null) throw new DomainException("عمر مفید (ماه) برای روش خط مستقیم الزامی است.");
        if (method == DepreciationMethod.Declining && annualRate is null) throw new DomainException("نرخ سالانه برای روش نزولی الزامی است.");
        if (method == DepreciationMethod.Immediate && salvage != 0) throw new DomainException("دارایی زیر حد نصاب یک‌جا مستهلک می‌شود و ارزش اسقاط ندارد.");
        if (method != DepreciationMethod.None && serviceDate is null) throw new DomainException("تاریخ بهره‌برداری دارایی استهلاک‌پذیر الزامی است.");
        if (serviceDate < acquiredOn) throw new DomainException("تاریخ بهره‌برداری نمی‌تواند پیش از تاریخ تحصیل باشد.");
        if (openingAccumulated < 0 || openingAccumulated > cost - salvage) throw new DomainException("استهلاک انباشته اول دوره باید بین صفر و بهای قابل استهلاک باشد.");
        if (openingDate is { } d)
        {
            if (PersianMonth.Day(d) != 1) throw new DomainException("تاریخ اول دوره باید روز اول یک ماه باشد.");
            if (acquiredOn >= d) throw new DomainException("دارایی اول دوره باید پیش از تاریخ اول دوره تحصیل شده باشد.");
        }
        else if (openingAccumulated > 0) throw new DomainException("استهلاک انباشته فقط برای دارایی اول دوره وارد می‌شود.");
        (GroupId, Method, SalvageValue, ServiceDate, OpeningDate) = (groupId, method, Math.Round(salvage, 4), serviceDate, openingDate);
        OpeningAccumulated = method == DepreciationMethod.None ? 0 : Math.Round(openingAccumulated, 4);
        (LifeMonths, AnnualRate) = (method == DepreciationMethod.StraightLine ? lifeMonths : null, method == DepreciationMethod.Declining ? annualRate : null);
    }

    public void Place(int? centerId, int? locationId, int? custodianId) => (CenterId, LocationId, CustodianId) = (centerId, locationId, custodianId);

    public void SetStatus(AssetStatus status) => Status = status;

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;

    internal static void CheckRates(int? lifeMonths, decimal? annualRate)
    {
        if (lifeMonths is < 1 or > 1200) throw new DomainException("عمر مفید باید بین ۱ تا ۱۲۰۰ ماه باشد.");
        if (annualRate is <= 0 or > 100) throw new DomainException("نرخ سالانه استهلاک باید بین صفر تا ۱۰۰ درصد باشد.");
    }
}

/// <summary>رویداد دارایی (ast.AssetDocs): تحصیل، مخارج بعدی، جابه‌جایی، فروش و کنارگذاری.</summary>
public class AssetDoc : AggregateRoot<long>
{
    public const string Module = "assets";
    public const string AcquireDocType = "ast_acquire";
    public const string OutDocType = "ast_out";

    private AssetDoc() { } // EF

    public AssetDoc(int assetId, int docNo, AssetDocKind kind, int createdBy, DateTime nowUtc) =>
        (AssetId, DocNo, Kind, CreatedBy, CreatedAt) = (assetId, docNo, kind, createdBy, nowUtc);

    public int AssetId { get; private set; }
    public int DocNo { get; private set; }
    public AssetDocKind Kind { get; private set; }
    public DateOnly DocDate { get; private set; }
    public AssetFunding? Funding { get; private set; }
    public decimal Amount { get; private set; }
    public decimal VatAmount { get; private set; }
    public int? PersonId { get; private set; }
    public string? InvoiceNo { get; private set; }
    public int? AddedMonths { get; private set; }
    public int? CenterId { get; private set; }
    public int? LocationId { get; private set; }
    public int? CustodianId { get; private set; }
    public decimal? OutCost { get; private set; }
    public decimal? OutAccumulated { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public long? PurchaseReturnId { get; private set; }

    public bool IsOut => Kind is AssetDocKind.Sale or AssetDocKind.Scrap or AssetDocKind.Returned;
    public decimal Total => Amount + VatAmount;
    /// <summary>سود (منفی = زیان) خروج: قیمت فروش منهای ارزش دفتری.</summary>
    public decimal Gain => IsOut && Kind != AssetDocKind.Returned ? Amount - (OutCost!.Value - OutAccumulated!.Value) : 0;
    /// <summary>کلید الگوی سند خودکار؛ null = سند ندارد.</summary>
    public string? PostingDocType => Kind == AssetDocKind.Returned ? null : IsOut ? OutDocType : Funding is AssetFunding.Supplier or AssetFunding.InProgress ? AcquireDocType : null;

    /// <summary>تحصیل یا مخارج بعدی.</summary>
    public void SetCost(DateOnly date, AssetFunding funding, decimal amount, decimal vat, int? personId, string? invoiceNo, int? addedMonths, string? description)
    {
        if (!Enum.IsDefined(funding)) throw new DomainException("روش تأمین دارایی معتبر نیست.");
        if (funding is AssetFunding.Opening or AssetFunding.PurchaseInvoice && Kind != AssetDocKind.Acquire) throw new DomainException("این روش تأمین برای مخارج بعدی نیست.");
        if (amount <= 0) throw new DomainException("مبلغ باید بزرگتر از صفر باشد.");
        if (vat < 0) throw new DomainException("ارزش افزوده نمی‌تواند منفی باشد.");
        if (vat > 0 && funding != AssetFunding.Supplier) throw new DomainException("ارزش افزوده فقط برای خرید نسیه از فروشنده ثبت می‌شود.");
        if (funding == AssetFunding.Supplier && personId is not > 0) throw new DomainException("فروشنده الزامی است.");
        if (addedMonths is < 0 or > 1200) throw new DomainException("افزایش عمر باید بین صفر تا ۱۲۰۰ ماه باشد.");
        (DocDate, Funding, Amount, VatAmount) = (date, funding, Math.Round(amount, 4), Math.Round(vat, 4));
        PersonId = funding == AssetFunding.Supplier || Kind == AssetDocKind.Acquire ? personId : null;
        InvoiceNo = AssetText.Optional(invoiceNo, "شماره فاکتور", 50);
        AddedMonths = Kind == AssetDocKind.Improve && addedMonths > 0 ? addedMonths : null;
        Description = AssetText.Optional(description, "شرح", 500);
    }

    /// <summary>محل دارایی از این رویداد به بعد (تحصیل و جابه‌جایی).</summary>
    public void SetPlace(DateOnly date, int? centerId, int? locationId, int? custodianId, string? description) =>
        (DocDate, CenterId, LocationId, CustodianId, Description) = (date, centerId, locationId, custodianId, AssetText.Optional(description, "شرح", 500));

    /// <summary>برگشت از خرید؛ سندش سند همان برگشت است.</summary>
    public void SetReturned(DateOnly date, long purchaseReturnId, decimal cost) => (DocDate, PurchaseReturnId, OutCost, OutAccumulated) = (date, purchaseReturnId, cost, 0);

    public void SetOut(DateOnly date, decimal price, decimal vat, int? buyerId, string? invoiceNo, decimal cost, decimal accumulated, string? description)
    {
        if (Kind == AssetDocKind.Sale)
        {
            if (buyerId is not > 0) throw new DomainException("خریدار الزامی است.");
            if (price <= 0) throw new DomainException("مبلغ فروش باید بزرگتر از صفر باشد (بدون فروش = کنارگذاری).");
            if (vat < 0) throw new DomainException("ارزش افزوده نمی‌تواند منفی باشد.");
            (Amount, VatAmount, PersonId, InvoiceNo) = (Math.Round(price, 4), Math.Round(vat, 4), buyerId, AssetText.Optional(invoiceNo, "شماره فاکتور", 50));
        }
        (DocDate, OutCost, OutAccumulated, Description) = (date, cost, accumulated, AssetText.Optional(description, "شرح", 500));
    }
}

/// <summary>محاسبه استهلاک یک دوره مالی (ast.DepreciationRuns).</summary>
public class DepreciationRun
{
    public const string DocType = "ast_depr";

    private readonly List<DepreciationLine> _lines = [];

    private DepreciationRun() { } // EF

    public DepreciationRun(int fiscalPeriodId, DateOnly start, DateOnly end, int userId, DateTime nowUtc) =>
        (FiscalPeriodId, StartDate, EndDate, RunBy, RunAt) = (fiscalPeriodId, start, end, userId, nowUtc);

    public int Id { get; private set; }
    public int FiscalPeriodId { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public DateTime RunAt { get; private set; }
    public int RunBy { get; private set; }

    public IReadOnlyList<DepreciationLine> Lines => _lines.AsReadOnly();

    public void Add(int assetId, int months, decimal amount, int centerId) => _lines.Add(new DepreciationLine(assetId, (short)months, amount, centerId));
}

public class DepreciationLine
{
    private DepreciationLine() { } // EF

    internal DepreciationLine(int assetId, short months, decimal amount, int centerId) => (AssetId, Months, Amount, CenterId) = (assetId, months, amount, centerId);

    public long Id { get; private set; }
    public int RunId { get; private set; }
    public int AssetId { get; private set; }
    public short Months { get; private set; }
    public decimal Amount { get; private set; }
    public int CenterId { get; private set; }
}

/// <summary>ماه شمسی به شکل یک عدد پیاپی (سال × ۱۲ + ماه − ۱) برای شمردن ماه‌ها.</summary>
public static class PersianMonth
{
    public static int Of(DateOnly date)
    {
        var s = PersianDate.ToPersian(date);
        return int.Parse(s[..4]) * 12 + int.Parse(s[5..7]) - 1;
    }

    public static int Day(DateOnly date) => int.Parse(PersianDate.ToPersian(date)[8..]);

    public static DateOnly FirstDay(int month) => PersianDate.FromPersian(month / 12, month % 12 + 1, 1);
}

internal static class AssetText
{
    public static string Required(string? value, string label, int max) => Optional(value, label, max) ?? throw new DomainException($"{label} الزامی است.");

    public static string? Optional(string? value, string label, int max)
    {
        var v = PersianText.NormalizeOrNull(value);
        return v is null || v.Length <= max ? v : throw new DomainException($"{label} حداکثر {max} نویسه است.");
    }
}
