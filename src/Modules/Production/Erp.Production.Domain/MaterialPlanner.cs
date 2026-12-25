namespace Erp.Production.Domain;

/// <param name="Make">فرمول فعال دارد و تولید می‌شود.</param>
/// <param name="Buy">خریدنی است.</param>
/// <param name="LeadDays">روز کاری از سفارش یا شروع تولید تا رسیدن.</param>
public sealed record PlanItem(int Id, bool Make, bool Buy, decimal OnHand, decimal MinStock, int LeadDays = 0, decimal? MinOrder = null, decimal? Multiple = null);

/// <param name="Source">«سفارش فروش 000012»؛ در نتیجه علت هر پیشنهاد است.</param>
public sealed record PlanEvent(int ItemId, DateOnly Date, decimal Quantity, string Source);

public sealed record PlanBomLine(int ProductId, int MaterialId, decimal PerUnit);

/// <param name="Start">شروع تولید یا تاریخ سفارش خرید.</param>
/// <param name="Late">با مدت تأمین کالا، باید پیش از امروز شروع می‌شد.</param>
public sealed record PlannedOrder(int ItemId, bool Make, decimal Quantity, DateOnly Need, DateOnly Start, bool Late, IReadOnlyList<string> Reasons);

/// <summary>سفارش یا دستوری که هست ولی دیر می‌رسد.</summary>
public sealed record PlanPullIn(int ItemId, string Source, decimal Quantity, DateOnly From, DateOnly To);

/// <summary>کمبودی که نه خریدنی است و نه فرمول فعال دارد.</summary>
public sealed record PlanProblem(int ItemId, decimal Quantity, DateOnly Need, IReadOnlyList<string> Reasons);

public sealed record MaterialPlan(IReadOnlyList<PlannedOrder> Orders, IReadOnlyList<PlanPullIn> PullIns, IReadOnlyList<PlanProblem> Problems);

/// <summary>
/// برنامه‌ریزی مواد (MRP) بدون دیتابیس: از محصول به مواد، موجودی هر کالا روز به روز با تقاضا و رسیده‌ها جلو می‌رود؛ هر جا کم بیاید اول
/// سفارش‌های در راهِ دیررس جلو کشیده می‌شود، بعد سفارش تازه پیشنهاد می‌شود و مواد سفارش تولید تقاضای کالاهای پایین‌تر است.
/// </summary>
public static class MaterialPlanner
{
    /// <param name="workDays">چند روز کاری بعد (منفی: قبل) از یک تاریخ.</param>
    /// <param name="bucketDays">نیازهای این چند روز با یک سفارش تأمین شود.</param>
    public static MaterialPlan Run(DateOnly today, IReadOnlyCollection<PlanItem> items, IEnumerable<PlanEvent> demands, IEnumerable<PlanEvent> supplies, IReadOnlyCollection<PlanBomLine> boms,
        Func<DateOnly, int, DateOnly> workDays, int bucketDays = 7)
    {
        DateOnly Day(DateOnly d) => d < today ? today : d; // گذشته = همین امروز لازم است
        var demandOf = demands.GroupBy(d => d.ItemId).ToDictionary(g => g.Key, g => g.Select(d => d with { Date = Day(d.Date) }).ToList());
        var supplyOf = supplies.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Select(s => s with { Date = Day(s.Date) }).OrderBy(s => s.Date).ToList());
        var bomOf = boms.ToLookup(b => b.ProductId);
        var (orders, pulls, problems) = (new List<PlannedOrder>(), new List<PlanPullIn>(), new List<PlanProblem>());

        foreach (var item in TopDown(items, boms))
        {
            var needs = demandOf.GetValueOrDefault(item.Id) ?? [];
            var coming = supplyOf.GetValueOrDefault(item.Id) ?? [];
            if (needs.Count == 0 && item.OnHand >= item.MinStock) continue;
            var balance = item.OnHand;
            var days = new SortedSet<DateOnly>(needs.Select(n => n.Date)) { today };
            foreach (var s in coming) days.Add(s.Date);
            foreach (var day in days)
            {
                foreach (var s in coming.Where(s => s.Date <= day).ToList()) { balance += s.Quantity; coming.Remove(s); }
                balance -= needs.Where(n => n.Date == day).Sum(n => n.Quantity);

                // نیاز واقعی با سفارشی که بعداً می‌رسد پوشیده می‌شود، اگر جلو بیفتد؛ نقطه سفارش عجله ندارد
                while (balance < 0 && coming.Count > 0)
                {
                    var s = coming[0];
                    coming.RemoveAt(0);
                    balance += s.Quantity;
                    pulls.Add(new PlanPullIn(item.Id, s.Source, s.Quantity, s.Date, day));
                }
                if (balance >= item.MinStock || balance >= 0 && coming.Count > 0) continue;

                // همه نیازهای چند روز بعد با همین سفارش
                var end = day.AddDays(Math.Max(bucketDays, 1) - 1);
                var (lowest, running) = (balance, balance);
                foreach (var next in needs.Where(n => n.Date > day && n.Date <= end).GroupBy(n => n.Date).OrderBy(g => g.Key)) lowest = Math.Min(lowest, running -= next.Sum(n => n.Quantity));
                var quantity = RoundUp(item.MinStock - lowest, item);
                var reasons = needs.Where(n => n.Date <= end && n.Date >= day).Select(n => n.Source).Distinct().ToList();
                if (reasons.Count == 0) reasons.Add("نقطه سفارش");
                balance += quantity;
                if (!item.Make && !item.Buy) { problems.Add(new PlanProblem(item.Id, quantity, day, reasons)); continue; }

                var start = workDays(day, -item.LeadDays);
                var late = start < today;
                if (late) start = today;
                orders.Add(new PlannedOrder(item.Id, item.Make, quantity, day, start, late, reasons));
                if (!item.Make) continue;
                foreach (var m in bomOf[item.Id])
                {
                    if (!demandOf.TryGetValue(m.MaterialId, out var list)) demandOf[m.MaterialId] = list = [];
                    list.Add(new PlanEvent(m.MaterialId, start, Math.Round(quantity * m.PerUnit, 6), $"تولید پیشنهادی ({string.Join("، ", reasons.Take(2))})"));
                }
            }
        }
        return new MaterialPlan(orders, pulls, problems);
    }

    private static decimal RoundUp(decimal quantity, PlanItem item)
    {
        if (item.MinOrder is { } min && quantity < min) quantity = min;
        if (item.Multiple is > 0 and var step) quantity = Math.Ceiling(quantity / step) * step;
        return Math.Round(quantity, 6);
    }

    /// <summary>هر کالا بعد از همه محصول‌هایی که در آن‌ها مصرف می‌شود (فرمول دور ندارد؛ اگر داشته باشد باقی به ترتیب خودشان می‌آیند).</summary>
    private static IEnumerable<PlanItem> TopDown(IReadOnlyCollection<PlanItem> items, IReadOnlyCollection<PlanBomLine> boms)
    {
        var known = items.ToDictionary(i => i.Id);
        var edges = boms.Where(b => known.ContainsKey(b.ProductId) && known.ContainsKey(b.MaterialId)).Select(b => (b.ProductId, b.MaterialId)).Distinct().ToList();
        var parents = edges.GroupBy(e => e.MaterialId).ToDictionary(g => g.Key, g => g.Count());
        var children = edges.ToLookup(e => e.ProductId, e => e.MaterialId);
        var ready = new Queue<int>(items.Where(i => !parents.ContainsKey(i.Id)).Select(i => i.Id));
        var seen = new HashSet<int>();
        while (ready.TryDequeue(out var id))
        {
            if (!seen.Add(id)) continue;
            yield return known[id];
            foreach (var child in children[id])
                if (--parents[child] == 0) ready.Enqueue(child);
        }
        foreach (var item in items) if (seen.Add(item.Id)) yield return item;
    }
}
