using Erp.Accounting.Domain.Budgets;
using Erp.SharedKernel.Domain;

namespace Erp.Accounting.Tests;

public class BudgetMathTests
{
    private sealed record Row(string Name, BudgetKey Key);

    [Fact]
    public void Move_goes_to_the_most_specific_line_only()
    {
        Row[] rows = [new("کل", new(80, null, null)), new("معین", new(8010, null, null)), new("مرکز", new(null, null, 7)), new("عامل", new(null, 5, null)), new("معین و مرکز", new(8010, null, 7)), new("همه", new(8010, 5, 7))];
        string? Match(int account, int general, int? factor, int? center) => BudgetMath.Match(rows, r => r.Key, account, general, factor, center)?.Name;
        Assert.Equal("همه", Match(8010, 80, 5, 7));
        Assert.Equal("معین و مرکز", Match(8010, 80, 6, 7));
        Assert.Equal("مرکز", Match(8110, 81, 5, 7));   // مرکز بر عامل مقدم است
        Assert.Equal("عامل", Match(8010, 80, 5, 9));   // عامل بر حساب مقدم است
        Assert.Equal("معین", Match(8010, 80, null, null));
        Assert.Equal("کل", Match(8020, 80, null, 9));
        Assert.Null(Match(8110, 81, null, null));
    }

    [Theory]
    [InlineData(1200)]
    [InlineData(7)]
    [InlineData(5)]
    [InlineData(1000000001)]
    public void Spread_keeps_the_total_and_never_goes_negative(decimal total)
    {
        decimal[] weights = [0, 5, -3, 1, 0, 0, 0, 0, 0, 0, 2, 0];
        foreach (var months in new[] { BudgetMath.Spread(total), BudgetMath.Spread(total, weights), BudgetMath.Spread(total, new decimal[12]) })
        {
            Assert.Equal(total, months.Sum());
            Assert.All(months, m => Assert.True(m >= 0));
        }
        Assert.Equal(0, BudgetMath.Spread(total, weights)[2]);
    }

    [Fact]
    public void Over_is_cumulative_to_date_or_yearly()
    {
        var budget = Enumerable.Repeat(100m, 12).ToArray();
        decimal[] Month(int no, decimal v) { var m = new decimal[12]; m[no - 1] = v; return m; }
        // ماه ۳ با صرفه‌جویی ماه‌های قبل پوشیده است؛ یک ریال بیشتر نه
        Assert.Null(BudgetMath.Over(BudgetBasis.ToDate, budget, Month(3, 300), Month(3, 300)));
        Assert.Equal((3, 300m, 301m), BudgetMath.Over(BudgetBasis.ToDate, budget, Month(3, 301), Month(3, 301)));
        Assert.Null(BudgetMath.Over(BudgetBasis.Year, budget, Month(3, 1200), Month(3, 1200)));
        Assert.Equal((12, 1200m, 1201m), BudgetMath.Over(BudgetBasis.Year, budget, Month(3, 1201), Month(3, 1)));
        // سندی که خرج را کم می‌کند مزاحم کسی نمی‌شود
        Assert.Null(BudgetMath.Over(BudgetBasis.ToDate, budget, Month(3, 900), Month(3, -50)));
        // سند عقب‌افتاده ماه ۱ که جمع ماه‌های بعد را از حد می‌گذراند
        var spent = Month(1, 100); spent[1] = 150;
        Assert.Equal((2, 200m, 250m), BudgetMath.Over(BudgetBasis.ToDate, budget, spent, Month(1, 100)));
    }

    [Fact]
    public void Approved_budget_changes_only_through_amendments()
    {
        var budget = new Budget(1, 1, DateTime.UnixEpoch);
        budget.SetHeader("بودجه", BudgetControl.Warn, BudgetBasis.ToDate, null);
        Assert.Throws<DomainException>(() => budget.Approve(1, DateTime.UnixEpoch));
        BudgetLineInput Line(int account, decimal year) => new(new(account, null, null), null, BudgetMath.Spread(year));
        Assert.Throws<DomainException>(() => budget.SetLines([Line(1, 10), Line(1, 20)]));
        budget.SetLines([Line(1, 1200), Line(2, 2400)]);
        budget.Approve(1, DateTime.UnixEpoch);
        Assert.Throws<DomainException>(() => budget.SetLines([Line(1, 10)]));
        Assert.Throws<DomainException>(() => budget.AddEmptyLine(new(2, null, null), null));
        Assert.Equal(0, budget.AddEmptyLine(new(3, null, null), null).Amounts.Sum());
        Assert.Throws<DomainException>(() => budget.ReturnToDraft(hasChanges: true));

        var change = new BudgetChange(1, 1, 1, DateTime.UnixEpoch);
        Assert.Throws<DomainException>(() => change.Set(new(2027, 1, 1), BudgetChangeKind.Transfer, null, [new(1, 1, -50), new(2, 1, 40)]));
        change.Set(new(2027, 1, 1), BudgetChangeKind.Transfer, null, [new(1, 1, -50), new(2, 1, 50)]);
        change.Approve(1, DateTime.UnixEpoch);
        Assert.Throws<DomainException>(() => change.Set(new(2027, 1, 1), BudgetChangeKind.Amendment, null, [new(1, 1, 5)]));
    }
}
