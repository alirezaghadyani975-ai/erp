using Erp.SharedKernel.Calendar;
using Erp.Treasury.Contracts;
using Erp.Treasury.Domain;

namespace Erp.Treasury.Application;

/// <summary>ستون هر قلم در گزارش دوره‌ها.</summary>
public enum ForecastGroup : byte { Cheque, Trade, Payroll, Plan }

/// <summary>آیا قلم در پیش‌بینی حساب می‌شود.</summary>
public enum ForecastState : byte
{
    Counted,
    /// <summary>کاربر گفته حساب نشود.</summary>
    Excluded,
    /// <summary>طلبی که خیلی از سررسیدش گذشته و تاریخ تازه‌ای برایش وارد نشده.</summary>
    Doubtful
}

/// <summary>یک دریافت یا پرداخت مورد انتظار.</summary>
/// <param name="Id">شناسه منبع؛ ۰ = برآورد (حقوق ماه‌های بعد) و تاریخش دستی عوض نمی‌شود.</param>
/// <param name="Due">سررسید خود منبع، پیش از دیرکرد و تاریخ دستی.</param>
/// <param name="Date">روزی که پول جابه‌جا می‌شود.</param>
/// <param name="Fund">حساب بانکی، وقتی معلوم است.</param>
public sealed record ForecastItem(ForecastKind Kind, long Id, CashDirection Direction, DateOnly Due, DateOnly Date, decimal Amount, string Title, int? PersonId, string? Person,
    int? BankAccountId, string? Url, ForecastState State = ForecastState.Counted, bool Adjusted = false, string? Note = null)
{
    public decimal Signed => Direction == CashDirection.In ? Amount : -Amount;

    public ForecastGroup Group => Kind switch
    {
        ForecastKind.ReceivedCheque or ForecastKind.IssuedCheque => ForecastGroup.Cheque,
        ForecastKind.Salary or ForecastKind.Insurance or ForecastKind.PayrollTax => ForecastGroup.Payroll,
        ForecastKind.Plan => ForecastGroup.Plan,
        _ => ForecastGroup.Trade
    };
}

/// <summary>آزمایش «اگر مشتریان دیرتر یا کمتر بدهند»؛ فقط چک‌ها، فاکتورها و سفارش‌های مشتریان.</summary>
public sealed record ForecastScenario(int DelayDays = 0, int CollectPercent = 100)
{
    public bool IsNormal => DelayDays == 0 && CollectPercent == 100;
}

public enum ForecastBucket : byte { Day, Week, Month }

public sealed record ForecastPeriod(DateOnly From, DateOnly To, string Title, string Label);

/// <summary>مانده روزانه و دوره‌بندی پیش‌بینی؛ بدون دیتابیس.</summary>
public static class CashCurve
{
    private static readonly string[] Months = ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];
    private static readonly string[] Weekdays = ["یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه", "شنبه"];

    public static string MonthTitle(int year, int month) => $"{Months[month - 1]} {year}";

    public static (int Year, int Month, int Day) Parts(DateOnly date)
    {
        var p = PersianDate.ToPersian(date).Split('/');
        return (int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]));
    }

    /// <summary>مانده پایان هر روز از امروز تا پایان افق.</summary>
    public static SortedDictionary<DateOnly, decimal> Daily(decimal opening, IEnumerable<ForecastItem> items, DateOnly today, DateOnly until)
    {
        var moves = items.Where(i => i.State == ForecastState.Counted && i.Date >= today && i.Date <= until).GroupBy(i => i.Date).ToDictionary(g => g.Key, g => g.Sum(i => i.Signed));
        var result = new SortedDictionary<DateOnly, decimal>();
        for (var d = today; d <= until; d = d.AddDays(1)) result[d] = opening += moves.GetValueOrDefault(d);
        return result;
    }

    /// <summary>دوره‌های پشت سر هم؛ اولین و آخرین دوره ممکن است ناقص باشد. هفته از شنبه است.</summary>
    public static List<ForecastPeriod> Periods(ForecastBucket bucket, DateOnly today, DateOnly until)
    {
        var result = new List<ForecastPeriod>();
        for (var from = today; from <= until;)
        {
            var (y, m, _) = Parts(from);
            var to = bucket switch
            {
                ForecastBucket.Day => from,
                ForecastBucket.Week => from.AddDays(((int)DayOfWeek.Friday - (int)from.DayOfWeek + 7) % 7),
                _ => PersianDate.FromPersian(y, m, PersianDate.DaysInMonth(y, m))
            };
            if (to > until) to = until;
            var (a, b) = (PersianDate.ToPersian(from), PersianDate.ToPersian(to));
            result.Add(bucket switch
            {
                ForecastBucket.Day => new(from, to, $"{Weekdays[(int)from.DayOfWeek]} {a}", a[5..]),
                ForecastBucket.Week => new(from, to, from == to ? a : $"{a} تا {b[5..]}", a[5..]),
                _ => new(from, to, MonthTitle(y, m), MonthTitle(y, m))
            });
            from = to.AddDays(1);
        }
        return result;
    }

    /// <summary>
    /// پول تسویه‌نشده یک طرف (علی‌الحساب) از قدیمی‌ترین بدهی‌اش کم می‌شود تا یک مبلغ دو بار حساب نشود. باقی پول برگردانده می‌شود.
    /// </summary>
    /// <param name="amounts">باقی هر بدهی به ترتیب سررسید؛ همین‌جا کم می‌شود.</param>
    public static decimal Offset(IList<decimal> amounts, decimal free)
    {
        for (var i = 0; i < amounts.Count && free > 0; i++)
        {
            var part = Math.Min(free, amounts[i]);
            amounts[i] -= part;
            free -= part;
        }
        return free;
    }
}

/// <summary>قاعده تاریخ رسیدن پول؛ بدون دیتابیس.</summary>
public sealed class ForecastRules(CashForecastSetting settings, WorkCalendar calendar, DateOnly today, ForecastScenario scenario)
{
    private DateOnly WorkDay(DateOnly date) => calendar.IsHoliday(date) ? calendar.AddWorkDays(date, 1) : date;
    private DateOnly NotPast(DateOnly date) => date < today ? today : date;

    /// <summary>طلب از مشتری: سررسید + دیرکرد معمول. سررسیدگذشته چند روز دیگر، و خیلی گذشته «مشکوک» مگر با تاریخ دستی.</summary>
    /// <param name="chosen">تاریخی که کاربر وارد کرده؛ همان است و فقط دیرکرد آزمایشی رویش می‌آید.</param>
    public (DateOnly Date, ForecastState State) FromCustomer(DateOnly due, DateOnly? chosen)
    {
        var late = today.AddDays(settings.OverdueDays);
        var (date, state) = chosen is { } c ? (c < today ? late : c, ForecastState.Counted)
            : due < today ? (late, today.DayNumber - due.DayNumber > settings.DoubtfulDays ? ForecastState.Doubtful : ForecastState.Counted)
            : (due.AddDays(settings.CustomerDelay), ForecastState.Counted);
        return (date.AddDays(scenario.DelayDays), state);
    }

    /// <summary>چک دریافتنی: اولین روز کاری از سررسید، و چند روز کاری تا نشستن به حساب.</summary>
    public (DateOnly Date, ForecastState State) ReceivedCheque(DateOnly due, DateOnly? chosen)
    {
        var date = chosen is { } c && c >= today ? c : calendar.AddWorkDays(WorkDay(NotPast(due)), settings.CollectDays);
        var state = chosen is null && today.DayNumber - due.DayNumber > settings.DoubtfulDays ? ForecastState.Doubtful : ForecastState.Counted;
        return (date.AddDays(scenario.DelayDays), state);
    }

    /// <summary>پرداخت ما: سررسیدگذشته یعنی همین امروز.</summary>
    public DateOnly Payment(DateOnly due, DateOnly? chosen) => NotPast(chosen ?? due);

    public DateOnly IssuedCheque(DateOnly due, DateOnly? chosen) => chosen is { } c ? NotPast(c) : WorkDay(NotPast(due));

    public DateOnly Salary(int year, int month)
    {
        var (y, m) = Next(year, month);
        return WorkDay(PersianDate.FromPersian(y, m, Math.Min(settings.PayDay, PersianDate.DaysInMonth(y, m))));
    }

    /// <summary>بیمه و مالیات حقوق: پایان ماه بعد.</summary>
    public static DateOnly PayrollDues(int year, int month)
    {
        var (y, m) = Next(year, month);
        return PersianDate.FromPersian(y, m, PersianDate.DaysInMonth(y, m));
    }

    public decimal Collected(decimal amount) => scenario.CollectPercent == 100 ? amount : Math.Round(amount * scenario.CollectPercent / 100, 0);

    public static (int Year, int Month) Next(int year, int month) => month == 12 ? (year + 1, 1) : (year, month + 1);
}

/// <summary>باقی فاکتورنشده یک سفارش (trs.vForecastOrders، فقط‌خواندنی).</summary>
public sealed class ForecastOrderRef
{
    public byte Kind { get; init; }
    public long Id { get; init; }
    public int DocNo { get; init; }
    public DateOnly DocDate { get; init; }
    public DateOnly? DeliveryDate { get; init; }
    public int PersonId { get; init; }
    public decimal Amount { get; init; }
}

/// <summary>جمع یک اجرای قطعی حقوق (trs.vForecastPayroll، فقط‌خواندنی).</summary>
public sealed class ForecastPayrollRef
{
    public int Id { get; init; }
    public short Year { get; init; }
    public byte Month { get; init; }
    public int WorkshopId { get; init; }
    public string Workshop { get; init; } = "";
    public decimal Net { get; init; }
    public decimal Insurance { get; init; }
    public decimal Tax { get; init; }
    public decimal Paid { get; init; }
}

public sealed class CustomerTermRef
{
    public int PersonId { get; init; }
    public short TermDays { get; init; }
}
