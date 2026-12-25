using Erp.Production.Domain;

namespace Erp.Accounting.Tests;

/// <summary>برنامه‌ریزی مواد بدون دیتابیس: محصول ۱ از نیم‌ساخته ۲ (×۲) و ماده ۳ (×۱)، نیم‌ساخته ۲ از ماده ۳ (×۵).</summary>
public class MaterialPlannerTests
{
    private static readonly DateOnly Today = new(2026, 1, 1);
    private static DateOnly D(int day) => Today.AddDays(day);
    private static readonly PlanBomLine[] Boms = [new(1, 2, 2), new(1, 3, 1), new(2, 3, 5)];

    private static MaterialPlan Run(PlanItem[] items, PlanEvent[] demands, PlanEvent[]? supplies = null, int bucket = 7) => MaterialPlanner.Run(Today, items, demands, supplies ?? [], Boms, (d, n) => d.AddDays(n), bucket);

    private static string Text(MaterialPlan p) => string.Join(" ", p.Orders.Select(o => $"{o.ItemId}:{o.Quantity:0.##}@{o.Start.DayNumber - Today.DayNumber}-{o.Need.DayNumber - Today.DayNumber}{(o.Late ? "!" : "")}"));

    [Fact]
    public void Explodes_level_by_level_and_nets_stock_once()
    {
        // ترتیب ورودی از پایین به بالاست؛ برنامه خودش از محصول شروع می‌کند
        PlanItem[] items = [new(3, false, true, 20, 0, 4), new(2, true, false, 5, 0, 2), new(1, true, false, 3, 0, 1)];
        var plan = Run(items, [new(1, D(20), 10, "سفارش فروش 1")]);
        // ۷ محصول؛ ۱۴−۵ = ۹ نیم‌ساخته؛ ماده: ۴۵ روز ۱۷ و ۷ روز ۱۹ (در یک بازه) منهای ۲۰
        Assert.Equal("1:7@19-20 2:9@17-19 3:32@13-17", Text(plan));
        Assert.Contains("سفارش فروش 1", plan.Orders[2].Reasons[0]);
    }

    [Fact]
    public void Pulls_in_late_supply_before_planning_more()
    {
        PlanItem[] items = [new(3, false, true, 0, 0)];
        var plan = Run(items, [new(3, D(5), 10, "الف"), new(3, D(30), 4, "ب")], [new(3, D(8), 12, "سفارش خرید 7")]);
        var pull = Assert.Single(plan.PullIns);
        Assert.Equal(("سفارش خرید 7", D(8), D(5)), (pull.Source, pull.From, pull.To));
        Assert.Equal("3:2@30-30", Text(plan));
    }

    [Fact]
    public void Lot_size_bucket_min_stock_and_lateness()
    {
        PlanItem[] items = [new(3, false, true, 2, 5, 10, 20, 12)];
        var plan = Run(items, [new(3, D(3), 4, "الف"), new(3, D(8), 6, "ب"), new(3, D(-5), 1, "عقب‌افتاده")]);
        // امروز: ۲−۱ = ۱ کمتر از ۵؛ تا ۶ روز بعد −۳ ← ۸، کمترین ۲۰، مضرب ۱۲ ← ۲۴؛ بعد هم کافی است
        Assert.Equal("3:24@0-0!", Text(plan));
        // نقطه سفارش با سفارشِ در راه کافی است و عجله نمی‌سازد
        Assert.Empty(Run([new(3, false, true, 2, 5)], [], [new(3, D(9), 10, "س")]).Orders);
        Assert.Equal("نقطه سفارش", Run([new(3, false, true, 2, 5)], []).Orders.Single().Reasons.Single());
    }

    [Fact]
    public void Item_without_bom_or_supplier_is_reported()
    {
        var plan = Run([new(9, false, false, 0, 0)], [new(9, D(1), 3, "الف")]);
        Assert.Empty(plan.Orders);
        Assert.Equal((9, 3m), (plan.Problems.Single().ItemId, plan.Problems.Single().Quantity));
    }
}
