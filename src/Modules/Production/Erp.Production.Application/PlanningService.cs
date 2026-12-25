using Erp.Production.Domain;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Production.Application;

/// <param name="Until">تقاضای بعد از این تاریخ حساب نمی‌شود؛ خالی = همه.</param>
/// <param name="BucketDays">نیازهای این چند روز با یک سفارش تأمین می‌شود.</param>
public sealed record PlanRequest(string? Until, int BucketDays = 7, bool UseMinStock = true);

/// <param name="Reasons">سفارش‌ها و دستورهایی که این نیاز از آن‌هاست.</param>
public sealed record PlanRowDto(int ItemId, string ItemCode, string ItemTitle, string Unit, bool Make, decimal OnHand, decimal Quantity, string Need, string Start, bool Late, string Reasons);

public sealed record PlanPullInDto(int ItemId, string Item, string Unit, string Source, decimal Quantity, string From, string To);

public sealed record PlanProblemDto(string Item, string Unit, decimal Quantity, string Need, string Reasons);

public sealed record PlanDto(List<PlanRowDto> Rows, List<PlanPullInDto> PullIns, List<PlanProblemDto> Problems);

public sealed record CenterCapacityDto(int CenterId, string Center, decimal? ManHoursPerDay, decimal? MachineHoursPerDay);

/// <summary>برنامه‌ریزی مواد (پیشنهاد دستور تولید و خرید) و بار مراکز؛ چیزی ذخیره نمی‌کند و هر بار از داده امروز حساب می‌شود.</summary>
public class PlanningService(IProductionDbContext db, IAccessControl access, TimeProvider clock, IWorkCalendar calendar)
{
    private DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));

    public async Task<PlanDto> RunAsync(PlanRequest r, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.Plan);
        if (access.Allowed(ScopeKind.Warehouse) is not null) throw new DomainException("برنامه‌ریزی مواد از جمع موجودی همه انبارها حساب می‌شود و برای کاربر محدود به چند انبار در دسترس نیست.");
        if (r.BucketDays is < 1 or > 90) throw new DomainException("بازه تجمیع نیاز باید بین ۱ تا ۹۰ روز باشد.");
        DateOnly? until = string.IsNullOrWhiteSpace(r.Until) ? null : PersianDate.Parse(r.Until);
        var today = Today;

        // فرمول هر محصول: پیش‌فرضِ معتبر امروز، وگرنه اولین فرمول معتبر
        var boms = (await db.Boms.AsNoTracking().Include(b => b.Materials).Where(b => b.IsActive).ToListAsync(ct)).Where(b => b.IsValidOn(today))
            .GroupBy(b => b.ProductId).Select(g => g.OrderByDescending(b => b.IsDefault).ThenBy(b => b.Id).First()).ToList();
        var made = boms.Select(b => b.ProductId).ToHashSet();
        var items = await db.Items.ToDictionaryAsync(i => i.Id, ct);
        var supply = await db.Supply.ToDictionaryAsync(s => s.ItemId, ct);

        var sales = await db.SalesLines.Where(l => l.IsGoods && l.Remaining > 0).ToListAsync(ct);
        var needs = await db.WorkOrderNeeds.ToListAsync(ct);
        var demands = sales.Select(l => new PlanEvent(l.ItemId, l.DeliveryDate ?? today, l.Remaining, $"سفارش فروش {l.DocNo:000000}"))
            .Concat(needs.Select(n => new PlanEvent(n.ItemId, n.NeedDate, n.Quantity, $"دستور تولید {n.DocNo:000000}"))).Where(d => until is null || d.Date <= until);
        var supplies = (await db.PurchaseLines.Where(l => l.Remaining > 0).ToListAsync(ct)).Select(l => new PlanEvent(l.ItemId, l.DeliveryDate ?? today, l.Remaining, $"سفارش خرید {l.DocNo:000000}"))
            .Concat((await db.WorkOrderProgress.Where(p => p.Remaining > 0).ToListAsync(ct)).Select(p => new PlanEvent(p.ItemId, p.DueDate, p.Remaining, $"دستور تولید {p.DocNo:000000}")))
            .Concat((await db.PurchaseRequests.Where(l => l.Remaining > 0).ToListAsync(ct)).Select(l => new PlanEvent(l.ItemId, l.NeededBy ?? today, l.Remaining, $"درخواست خرید {l.DocNo:000000}")));

        var days = await calendar.GetAsync(ct);
        var plan = MaterialPlanner.Run(today,
            items.Values.Select(i => new PlanItem(i.Id, i.CanOutput && made.Contains(i.Id), i.CanPurchase, supply.GetValueOrDefault(i.Id)?.OnHand ?? 0, r.UseMinStock && i.IsActive ? supply.GetValueOrDefault(i.Id)?.MinStock ?? 0 : 0,
                i.LeadTimeDays ?? 0, i.MinOrderQuantity, i.OrderMultiple)).ToList(),
            demands, supplies, boms.SelectMany(b => b.Materials.Select(m => new PlanBomLine(b.ProductId, m.ItemId, m.Quantity * (1 + m.LossPercent / 100) / b.BaseQuantity))).ToList(), days.AddWorkDays, r.BucketDays);

        string Text(int id) => items[id].Text;
        static string Reasons(IReadOnlyList<string> list) => string.Join("، ", list.Take(4)) + (list.Count > 4 ? $" و {list.Count - 4} مورد دیگر" : "");
        return new PlanDto(
            plan.Orders.OrderByDescending(o => o.Make).ThenBy(o => o.Start).ThenBy(o => items[o.ItemId].Code, StringComparer.Ordinal).Select(o => new PlanRowDto(o.ItemId, items[o.ItemId].Code, items[o.ItemId].Title, items[o.ItemId].Unit, o.Make,
                supply.GetValueOrDefault(o.ItemId)?.OnHand ?? 0, o.Quantity, PersianDate.ToPersian(o.Need), PersianDate.ToPersian(o.Start), o.Late, Reasons(o.Reasons))).ToList(),
            plan.PullIns.Select(p => new PlanPullInDto(p.ItemId, Text(p.ItemId), items[p.ItemId].Unit, p.Source, p.Quantity, PersianDate.ToPersian(p.From), PersianDate.ToPersian(p.To))).ToList(),
            plan.Problems.Select(p => new PlanProblemDto(Text(p.ItemId), items[p.ItemId].Unit, p.Quantity, PersianDate.ToPersian(p.Need), Reasons(p.Reasons))).ToList());
    }

    // ---------------- بار مراکز ----------------

    public async Task<List<CenterCapacityDto>> CapacitiesAsync(CancellationToken ct)
    {
        access.Demand(ProductionPermissions.Plan);
        var set = await db.Capacities.AsNoTracking().ToDictionaryAsync(c => c.CostCenterId, ct);
        return (await db.Centers.Where(c => c.IsProduction && c.IsActive).OrderBy(c => c.Title).ToListAsync(ct))
            .Select(c => new CenterCapacityDto(c.Id, c.Title, set.GetValueOrDefault(c.Id)?.ManHoursPerDay, set.GetValueOrDefault(c.Id)?.MachineHoursPerDay)).ToList();
    }

    public async Task SaveCapacitiesAsync(List<CenterCapacityDto> rows, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.OrderRelease);
        var ids = (await db.Centers.Where(c => c.IsProduction).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var set = await db.Capacities.ToDictionaryAsync(c => c.CostCenterId, ct);
        foreach (var r in rows)
        {
            if (!ids.Contains(r.CenterId)) throw new DomainException($"مرکز «{r.Center}» تولیدی نیست.");
            if (!set.TryGetValue(r.CenterId, out var c))
            {
                if (r.ManHoursPerDay is null && r.MachineHoursPerDay is null) continue;
                db.Add(c = new CenterCapacity(r.CenterId));
            }
            c.Set(r.ManHoursPerDay, r.MachineHoursPerDay);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// ساعت استاندارد مانده دستورهای باز در هر هفته و مرکز، در برابر ظرفیت روزهای کاری همان هفته. ساعت هر دستور روی روزهای کاری شروع تا موعدش
    /// یکنواخت پخش می‌شود؛ دستور عقب‌افتاده همه‌اش در هفته جاری است.
    /// </summary>
    public async Task<ReportTable> LoadAsync(int weeks, CancellationToken ct)
    {
        access.Demand(ProductionPermissions.Plan);
        if (weeks is < 1 or > 52) throw new DomainException("تعداد هفته باید بین ۱ تا ۵۲ باشد.");
        var (today, days) = (Today, await calendar.GetAsync(ct));
        static DateOnly Saturday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 1) % 7));
        var first = Saturday(today);
        var last = first.AddDays(weeks * 7 - 1);
        var orders = await db.WorkOrderProgress.Where(p => p.Remaining > 0).ToListAsync(ct);
        var bomIds = orders.Select(o => o.BomId).Distinct().ToList();
        var boms = await db.Boms.AsNoTracking().Include(b => b.Operations).Where(b => bomIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        var load = new Dictionary<(int Center, DateOnly Week), (decimal Man, decimal Machine, HashSet<int> Orders)>();
        foreach (var o in orders)
        {
            var bom = boms[o.BomId];
            var start = o.StartDate is { } s && s > today ? s : today;
            var end = o.DueDate > start ? o.DueDate : start;
            var span = new List<DateOnly>();
            for (var d = start; d <= end; d = d.AddDays(1)) if (!days.IsHoliday(d)) span.Add(d);
            if (span.Count == 0) span.Add(start);
            foreach (var week in span.GroupBy(Saturday).Where(w => w.Key <= last))
                foreach (var op in bom.Operations)
                {
                    var share = bom.Ratio(o.Remaining) * week.Count() / span.Count / 3600;
                    var key = (op.CostCenterId, week.Key);
                    var x = load.TryGetValue(key, out var have) ? have : (Man: 0m, Machine: 0m, Orders: []);
                    x.Orders.Add(o.DocNo);
                    load[key] = (x.Man + op.ManSeconds * share, x.Machine + op.MachineSeconds * share, x.Orders);
                }
        }
        var centers = await db.Centers.Where(c => c.IsProduction).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var caps = await db.Capacities.AsNoTracking().ToDictionaryAsync(c => c.CostCenterId, ct);
        static decimal? Percent(decimal value, decimal? capacity) => capacity is > 0 and var c ? Math.Round(value / c * 100, 0) : null;
        ReportRow Row(string title, decimal man, decimal? manCap, decimal machine, decimal? machineCap, string? orderText, List<ReportRow>? children) => new(new Dictionary<string, object?>
        {
            ["title"] = title, ["man"] = Math.Round(man, 1), ["manCap"] = manCap, ["manLoad"] = Percent(man, manCap), ["machine"] = Math.Round(machine, 1), ["machineCap"] = machineCap, ["machineLoad"] = Percent(machine, machineCap), ["orders"] = orderText
        }, children);
        var rows = load.GroupBy(l => l.Key.Center).OrderBy(g => centers.GetValueOrDefault(g.Key, "?"), StringComparer.Ordinal).Select(g =>
        {
            var cap = caps.GetValueOrDefault(g.Key);
            decimal Days(DateOnly week) => days.WorkDays(week < today ? today : week, week.AddDays(6));
            var children = g.OrderBy(w => w.Key.Week).Select(w => Row($"هفته {PersianDate.ToPersian(w.Key.Week)}", w.Value.Man, cap?.ManHoursPerDay * Days(w.Key.Week), w.Value.Machine, cap?.MachineHoursPerDay * Days(w.Key.Week),
                string.Join("، ", w.Value.Orders.Order().Take(8).Select(n => n.ToString("000000"))), null)).ToList();
            decimal? Sum(string key) => children.All(c => c[key] is null) ? null : children.Sum(c => c[key] as decimal? ?? 0);
            return Row(centers.GetValueOrDefault(g.Key, "?"), g.Sum(w => w.Value.Man), Sum("manCap"), g.Sum(w => w.Value.Machine), Sum("machineCap"), null, children);
        }).ToList();
        static ReportColumn Num(string key, string title, string group, bool sum = true) => new(key, title, ReportColumnKind.Number, group, sum);
        return new ReportTable("بار مراکز تولید", [$"مانده دستورهای باز از {PersianDate.ToPersian(first)} تا {PersianDate.ToPersian(last)}"],
            [new ReportColumn("title", "مرکز / هفته"), Num("man", "لازم", "نفر-ساعت"), Num("manCap", "ظرفیت", "نفر-ساعت"), Num("manLoad", "درصد بار", "نفر-ساعت", false),
                Num("machine", "لازم", "ماشین-ساعت"), Num("machineCap", "ظرفیت", "ماشین-ساعت"), Num("machineLoad", "درصد بار", "ماشین-ساعت", false), new ReportColumn("orders", "دستورها")],
            rows, false, "به تفکیک هفته");
    }
}
