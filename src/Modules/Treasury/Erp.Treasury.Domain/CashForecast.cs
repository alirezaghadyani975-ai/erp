using System.Globalization;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;

namespace Erp.Treasury.Domain;

public enum CashDirection : byte
{
    In = 1,
    Out = 2
}

public enum CashPlanRepeat : byte
{
    Once = 0,
    Weekly = 1,
    Monthly = 2,
    Quarterly = 3,
    HalfYearly = 4,
    Yearly = 5
}

/// <summary>
/// دریافت یا پرداخت ثابت (trs.CashPlans) که فرمی در برنامه ندارد: اجاره، قسط وام بانکی، مالیات، ... . فقط در پیش‌بینی نقدینگی می‌آید و سندی ندارد؛
/// نوبتی که تاریخش گذشته انجام‌شده فرض می‌شود.
/// </summary>
public class CashPlan : Entity<int>
{
    private static readonly PersianCalendar Calendar = new();

    private CashPlan() { } // EF

    public CashPlan(string title) => Title = Texts.Required(title, "عنوان", 150);

    public string Title { get; private set; } = null!;
    public CashDirection Direction { get; private set; }
    public decimal Amount { get; private set; }
    public DateOnly FirstDate { get; private set; }
    public CashPlanRepeat Repeat { get; private set; }
    /// <summary>تعداد نوبت؛ خالی = ادامه دارد.</summary>
    public short? Occurrences { get; private set; }
    /// <summary>نوبت‌های تا این تاریخ انجام شده‌اند (برای نوبتی که زودتر از موعد انجام شده).</summary>
    public DateOnly? DoneThrough { get; private set; }
    public int? PersonId { get; private set; }
    public int? BankAccountId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string? Description { get; private set; }

    public void Update(string title, CashDirection direction, decimal amount, DateOnly firstDate, CashPlanRepeat repeat, int? occurrences, int? personId, int? bankAccountId,
        bool active, string? description)
    {
        if (!Enum.IsDefined(direction) || !Enum.IsDefined(repeat)) throw new DomainException("نوع یا تکرار معتبر نیست.");
        if (Math.Round(amount, 0) <= 0) throw new DomainException("مبلغ هر نوبت باید بزرگتر از صفر باشد.");
        if (repeat == CashPlanRepeat.Once) occurrences = null;
        if (occurrences is < 1 or > 1000) throw new DomainException("تعداد نوبت باید بین ۱ و ۱۰۰۰ باشد؛ برای همیشگی خالی بگذارید.");
        if (firstDate != FirstDate || repeat != Repeat) DoneThrough = null; // نوبت‌ها عوض شده‌اند
        Title = Texts.Required(title, "عنوان", 150);
        Description = Texts.Optional(description, "توضیحات", 500);
        (Direction, Amount, FirstDate, Repeat, Occurrences, PersonId, BankAccountId, IsActive) = (direction, Math.Round(amount, 0), firstDate, repeat, (short?)occurrences, personId, bankAccountId, active);
    }

    /// <summary>نوبت‌های انجام‌نشده در بازه، با خود هر دو روز.</summary>
    public IEnumerable<DateOnly> Between(DateOnly from, DateOnly to)
    {
        if (DoneThrough is { } done && done >= from) from = done.AddDays(1);
        for (var i = 0; Occurrences is not { } count || i < count; i++)
        {
            var date = At(i);
            if (date > to) yield break;
            if (date >= from) yield return date;
            if (Repeat == CashPlanRepeat.Once) yield break;
        }
    }

    /// <summary>اولین نوبت انجام‌نشده از یک تاریخ به بعد؛ تمام‌شده = null.</summary>
    public DateOnly? NextFrom(DateOnly date) => Between(date, (FirstDate > date ? FirstDate : date).AddYears(3)).Select(d => (DateOnly?)d).FirstOrDefault();

    /// <summary>آخرین نوبت؛ همیشگی = null.</summary>
    public DateOnly? LastDate => Repeat == CashPlanRepeat.Once ? FirstDate : Occurrences is { } n ? At(n - 1) : null;

    /// <summary>نوبت بعدی زودتر انجام شده و دیگر در پیش‌بینی نمی‌آید.</summary>
    public void MarkDone(DateOnly date) => DoneThrough = date;

    /// <summary>برگرداندن «انجام شد».</summary>
    public void ClearDone() => DoneThrough = null;

    /// <summary>روز همان روز اولین نوبت می‌ماند؛ در ماه کوتاه‌تر آخرین روز ماه.</summary>
    private DateOnly At(int index)
    {
        if (Repeat == CashPlanRepeat.Weekly) return FirstDate.AddDays(7 * index);
        var step = Repeat switch { CashPlanRepeat.Monthly => 1, CashPlanRepeat.Quarterly => 3, CashPlanRepeat.HalfYearly => 6, CashPlanRepeat.Yearly => 12, _ => 0 };
        return AddMonths(FirstDate, step * index);
    }

    public static DateOnly AddMonths(DateOnly date, int months)
    {
        var dt = date.ToDateTime(TimeOnly.MinValue);
        var i = Calendar.GetYear(dt) * 12 + Calendar.GetMonth(dt) - 1 + months;
        var (y, m) = (i / 12, i % 12 + 1);
        return PersianDate.FromPersian(y, m, Math.Min(Calendar.GetDayOfMonth(dt), PersianDate.DaysInMonth(y, m)));
    }
}

/// <summary>منبع یک قلم پیش‌بینی (trs.CashDates.SourceKind)؛ ۱ تا ۶ همان InvoiceKind است.</summary>
public enum ForecastKind : byte
{
    SalesInvoice = 1,
    PurchaseInvoice = 2,
    Expense = 3,
    AssetPurchase = 4,
    AssetSale = 5,
    ImportCost = 6,
    ReceivedCheque = 11,
    IssuedCheque = 12,
    SalesOrder = 21,
    PurchaseOrder = 22,
    Salary = 31,
    Insurance = 32,
    PayrollTax = 33,
    CurrencyDebt = 41,
    Plan = 51
}

/// <summary>تاریخ مورد انتظار کاربر برای یک فاکتور، چک، سفارش یا حقوق (trs.CashDates)، یا «در پیش‌بینی حساب نشود».</summary>
public class CashDate : Entity<long>
{
    private CashDate() { } // EF

    public CashDate(ForecastKind kind, long sourceId) => (ForecastKind, SourceId) = (kind, sourceId);

    public ForecastKind ForecastKind { get; private set; }
    public long SourceId { get; private set; }
    public DateOnly? ExpectedDate { get; private set; }
    public bool Excluded { get; private set; }
    public string? Note { get; private set; }

    /// <param name="expected">خالی = حساب نشود.</param>
    public void Set(DateOnly? expected, string? note)
    {
        (ExpectedDate, Excluded) = (expected, expected is null);
        Note = Texts.Optional(note, "یادداشت", 200);
    }
}

/// <summary>پیش‌فرض‌های پیش‌بینی نقدینگی (trs.CashForecastSettings، یک ردیف).</summary>
public class CashForecastSetting : Entity<byte>
{
    private CashForecastSetting() { } // EF

    /// <summary>موجودی نباید از این کمتر شود.</summary>
    public decimal MinBalance { get; private set; }
    public short ReceivableDays { get; private set; }
    public short PayableDays { get; private set; }
    public short CustomerDelay { get; private set; }
    public short OverdueDays { get; private set; }
    public short DoubtfulDays { get; private set; }
    public byte CollectDays { get; private set; }
    public bool UseOrders { get; private set; }
    public bool UsePayroll { get; private set; }
    public byte PayDay { get; private set; }

    public void Update(decimal minBalance, int receivableDays, int payableDays, int customerDelay, int overdueDays, int doubtfulDays, int collectDays, bool useOrders, bool usePayroll, int payDay)
    {
        if (minBalance < 0) throw new DomainException("حداقل موجودی منفی نمی‌شود.");
        Range(receivableDays, 0, 1000, "مهلت مشتری");
        Range(payableDays, 0, 1000, "مهلت پرداخت به تأمین‌کننده");
        Range(customerDelay, 0, 365, "دیرکرد معمول مشتری");
        Range(overdueDays, 0, 365, "رسیدن طلب سررسیدگذشته");
        Range(doubtfulDays, 1, 3000, "طلب مشکوک");
        Range(collectDays, 0, 10, "روز وصول چک");
        Range(payDay, 1, 31, "روز پرداخت حقوق");
        MinBalance = Math.Round(minBalance, 0);
        (ReceivableDays, PayableDays, CustomerDelay, OverdueDays, DoubtfulDays) = ((short)receivableDays, (short)payableDays, (short)customerDelay, (short)overdueDays, (short)doubtfulDays);
        (CollectDays, UseOrders, UsePayroll, PayDay) = ((byte)collectDays, useOrders, usePayroll, (byte)payDay);
    }

    private static void Range(int value, int min, int max, string label)
    {
        if (value < min || value > max) throw new DomainException($"{label} باید بین {min} و {max} باشد.");
    }
}
