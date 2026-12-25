using System.Runtime.CompilerServices;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;

namespace Erp.Accounting.Tests;

/// <summary>قاعده‌های پیش‌بینی نقدینگی بدون دیتابیس: نوبت‌ها، تاریخ رسیدن پول، دوره‌ها و مانده روزانه.</summary>
public class CashForecastRuleTests
{
    private static DateOnly D(string persian) => PersianDate.Parse(persian);
    private static string[] Text(IEnumerable<DateOnly> dates) => dates.Select(PersianDate.ToPersian).ToArray();

    private static CashPlan Plan(string first, CashPlanRepeat repeat, int? count = null)
    {
        var plan = new CashPlan("قسط");
        plan.Update("قسط", CashDirection.Out, 100, D(first), repeat, count, null, null, true, null);
        return plan;
    }

    private static CashForecastSetting Settings(int delay = 0, int overdue = 30, int doubtful = 180, int collect = 1, int payDay = 5)
    {
        var s = (CashForecastSetting)RuntimeHelpers.GetUninitializedObject(typeof(CashForecastSetting));
        s.Update(0, 30, 30, delay, overdue, doubtful, collect, true, true, payDay);
        return s;
    }

    [Fact]
    public void Plan_repeats_on_the_same_day_and_shortens_only_in_short_months()
    {
        Assert.Equal(["1405/06/31", "1405/07/30", "1405/08/30"], Text(Plan("1405/06/31", CashPlanRepeat.Monthly).Between(D("1405/06/01"), D("1405/08/30"))));
        Assert.Equal(["1406/01/31"], Text(Plan("1405/06/31", CashPlanRepeat.Monthly).Between(D("1406/01/15"), D("1406/02/01")))); // بعد از ماه کوتاه دوباره ۳۱
        Assert.Equal(["1405/10/01", "1406/01/01"], Text(Plan("1405/01/01", CashPlanRepeat.Quarterly).Between(D("1405/08/01"), D("1406/03/01"))));
        Assert.Equal(["1405/10/05", "1405/10/12"], Text(Plan("1405/09/28", CashPlanRepeat.Weekly).Between(D("1405/10/01"), D("1405/10/12"))));

        var loan = Plan("1405/01/20", CashPlanRepeat.Monthly, 3);
        Assert.Equal("1405/03/20", PersianDate.ToPersian(loan.LastDate!.Value));
        Assert.Single(loan.Between(D("1405/03/01"), D("1407/01/01")));
        Assert.Null(loan.NextFrom(D("1405/03/21")));

        var once = Plan("1405/12/01", CashPlanRepeat.Once, 5);
        Assert.Null(once.Occurrences);
        Assert.Equal(D("1405/12/01"), once.NextFrom(D("1405/01/01")));
        Assert.Null(once.NextFrom(D("1405/12/02")));
        Assert.Equal(D("1412/01/01"), Plan("1412/01/01", CashPlanRepeat.Yearly).NextFrom(D("1405/01/01"))); // شروع دور
    }

    [Fact]
    public void Early_payment_skips_one_turn_until_the_schedule_changes()
    {
        var rent = Plan("1405/01/10", CashPlanRepeat.Monthly);
        rent.MarkDone(D("1405/05/10"));
        Assert.Equal(["1405/06/10"], Text(rent.Between(D("1405/05/01"), D("1405/06/30"))));
        rent.ClearDone();
        Assert.Equal(D("1405/05/10"), rent.NextFrom(D("1405/05/01")));

        rent.MarkDone(D("1405/05/10"));
        rent.Update("اجاره", CashDirection.Out, 200, D("1405/01/10"), CashPlanRepeat.Monthly, null, null, null, true, null);
        Assert.NotNull(rent.DoneThrough); // تغییر مبلغ نوبت‌ها را عوض نمی‌کند
        rent.Update("اجاره", CashDirection.Out, 200, D("1405/01/15"), CashPlanRepeat.Monthly, null, null, null, true, null);
        Assert.Null(rent.DoneThrough);
        Assert.Throws<DomainException>(() => rent.Update("اجاره", CashDirection.Out, 0, D("1405/01/15"), CashPlanRepeat.Monthly, null, null, null, true, null));
        Assert.Throws<DomainException>(() => rent.Update("اجاره", CashDirection.Out, 1, D("1405/01/15"), CashPlanRepeat.Monthly, 0, null, null, true, null));
    }

    [Fact]
    public void Customer_money_is_late_or_doubtful_and_our_debt_is_due_today()
    {
        var today = D("1405/06/10");
        var rules = new ForecastRules(Settings(delay: 7), WorkCalendar.Everyday, today, new());
        Assert.Equal((D("1405/06/27"), ForecastState.Counted), rules.FromCustomer(D("1405/06/20"), null));
        Assert.Equal((today.AddDays(30), ForecastState.Counted), rules.FromCustomer(D("1405/06/09"), null));
        Assert.Equal(ForecastState.Doubtful, rules.FromCustomer(D("1404/10/01"), null).State);
        Assert.Equal((D("1405/07/01"), ForecastState.Counted), rules.FromCustomer(D("1404/10/01"), D("1405/07/01"))); // تاریخ دستی همان است
        Assert.Equal(today.AddDays(30), rules.FromCustomer(D("1405/06/20"), D("1405/06/01")).Date);                   // قولش گذشته
        Assert.Equal(today, rules.Payment(D("1405/02/01"), null));
        Assert.Equal(today, rules.Payment(D("1405/08/01"), D("1405/06/01")));
        Assert.Equal(D("1405/08/01"), rules.Payment(D("1405/02/01"), D("1405/08/01")));

        var worse = new ForecastRules(Settings(), WorkCalendar.Everyday, today, new(15, 80));
        Assert.Equal(D("1405/07/04"), worse.FromCustomer(D("1405/06/20"), null).Date);
        Assert.Equal(D("1405/07/16"), worse.FromCustomer(D("1405/06/20"), D("1405/07/01")).Date);
        Assert.Equal((800m, 1m), (worse.Collected(1000), worse.Collected(1)));
    }

    [Fact]
    public void Cheques_and_salary_move_to_working_days()
    {
        var calendar = new WorkCalendar([new(1405, new HashSet<DayOfWeek> { DayOfWeek.Friday }, new Dictionary<DateOnly, bool> { [D("1405/07/04")] = true })]);
        var today = D("1405/06/28");
        var rules = new ForecastRules(Settings(payDay: 31), calendar, today, new());
        Assert.Equal(DayOfWeek.Friday, D("1405/07/03").DayOfWeek);
        Assert.Equal(D("1405/07/06"), rules.ReceivedCheque(D("1405/07/03"), null).Date);  // جمعه و شنبه تعطیل: یکشنبه وصول، دوشنبه در حساب
        Assert.Equal(D("1405/07/05"), rules.IssuedCheque(D("1405/07/03"), null));
        Assert.Equal(D("1405/07/03"), rules.IssuedCheque(D("1405/07/20"), D("1405/07/03"))); // تاریخ دستی جابه‌جا نمی‌شود
        Assert.Equal(today, rules.IssuedCheque(D("1405/06/01"), null));
        Assert.Equal(ForecastState.Doubtful, rules.ReceivedCheque(D("1404/06/01"), null).State);
        Assert.Equal(D("1405/07/30"), rules.Salary(1405, 6));   // روز ۳۱ در ماه ۳۰ روزه
        Assert.Equal(D("1406/01/31"), rules.Salary(1405, 12));
        Assert.Equal(D("1405/07/30"), ForecastRules.PayrollDues(1405, 6));
    }

    [Fact]
    public void Periods_cover_every_day_once_and_lows_inside_a_period_are_seen()
    {
        var (today, until) = (D("1405/06/28"), D("1405/08/05"));
        foreach (var bucket in Enum.GetValues<ForecastBucket>())
        {
            var periods = CashCurve.Periods(bucket, today, until);
            Assert.Equal((today, until), (periods[0].From, periods[^1].To));
            Assert.All(periods.Zip(periods.Skip(1)), p => Assert.Equal(p.First.To.AddDays(1), p.Second.From));
        }
        var weeks = CashCurve.Periods(ForecastBucket.Week, today, until);
        Assert.All(weeks.Skip(1), w => Assert.Equal(DayOfWeek.Saturday, w.From.DayOfWeek));
        Assert.Equal(["شهریور 1405", "مهر 1405", "آبان 1405"], CashCurve.Periods(ForecastBucket.Month, today, until).Select(p => p.Title));

        ForecastItem Item(string date, CashDirection direction, decimal amount, ForecastState state = ForecastState.Counted) =>
            new(ForecastKind.Plan, 1, direction, D(date), D(date), amount, "قلم", null, null, null, null, state);
        var daily = CashCurve.Daily(100, [Item("1405/06/30", CashDirection.Out, 150), Item("1405/07/02", CashDirection.In, 500), Item("1405/07/02", CashDirection.In, 999, ForecastState.Excluded), Item("1405/09/01", CashDirection.Out, 7)], today, until);
        Assert.Equal((100m, -50m, 450m, 450m), (daily[today], daily[D("1405/07/01")], daily[D("1405/07/02")], daily[until]));
    }

    [Fact]
    public void Unsettled_money_covers_the_oldest_debts_first()
    {
        List<decimal> debts = [300, 1000, 2000];
        Assert.Equal(0m, CashCurve.Offset(debts, 500));
        Assert.Equal([0m, 800m, 2000m], debts);
        Assert.Equal(200m, CashCurve.Offset(debts, 3000));
        Assert.All(debts, d => Assert.Equal(0m, d));
    }
}
