using Erp.Assets.Domain;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Assets.Application;

/// <summary>بازه شمسی؛ «از» خالی = ابتدای سال «تا»، «تا» خالی = امروز.</summary>
public sealed record AssetReportFilter(string? From, string? To, int? GroupId = null, int? CenterId = null);

/// <summary>گزارش‌های دارایی ثابت: صورت دارایی‌ها در یک تاریخ، جدول گردش، استهلاک به تفکیک مرکز و کنترل با دفتر معین.</summary>
public class AssetReportService(IAssetsDbContext db, IAccessControl access, TimeProvider clock)
{
    public static readonly IReadOnlyList<(string Key, string Title, string Help)> Types =
    [
        ("register", "صورت دارایی‌ها", "بها، استهلاک انباشته و ارزش دفتری هر دارایی در پایان «تا تاریخ»؛ دارایی خارج‌شده نمی‌آید."),
        ("movement", "جدول گردش دارایی‌ها", "بها و استهلاک انباشته ابتدای دوره، افزایش، کاهش و پایان دوره هر نوع (یادداشت همراه صورت‌های مالی)."),
        ("centers", "استهلاک مراکز هزینه", "استهلاک محاسبه‌شده بازه برای هر مرکز هزینه و دارایی‌هایش."),
        ("events", "خرید، مخارج و خروج", "دارایی‌های تحصیل‌شده، مخارج بعدی، فروش و کنارگذاری بازه با سود و زیان."),
        ("ledger", "کنترل با دفتر", "جمع بها و استهلاک انباشته دارایی‌ها در برابر مانده معین‌های انواع دارایی تا «تا تاریخ». اختلاف یعنی سند دستی روی این معین‌ها خورده یا دارایی ثبت نشده است."),
    ];

    public async Task<ReportTable> RunAsync(string type, AssetReportFilter f, CancellationToken ct)
    {
        access.Demand(AssetPermissions.Reports);
        var to = PersianDate.TryParse(f.To, out var t) ? t : DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var from = PersianDate.TryParse(f.From, out var s) ? s : PersianDate.FromPersian(PersianDate.PersianYear(to), 1, 1);
        var groups = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, ct);
        var states = (await AssetBook.LoadAsync(db, null, ct)).Where(x => f.GroupId is null || x.Asset.GroupId == f.GroupId).ToList();
        string Group(int id) => groups[id].Title;
        static string Title(AssetState x) => $"{x.Asset.Code} - {x.Asset.Title}";
        List<string> range = [$"از {PersianDate.ToPersian(from)} تا {PersianDate.ToPersian(to)}"], at = [$"تا {PersianDate.ToPersian(to)}"];
        if (f.GroupId is int only) { range.Add($"نوع {Group(only)}"); at.Add($"نوع {Group(only)}"); }

        switch (type)
        {
            case "movement":
            {
                // مانده ابتدا = پایان روز پیش از بازه؛ دارایی خارج‌شده در بازه، در «کاهش» می‌آید
                var before = from.AddDays(-1);
                bool OutBy(AssetState x, DateOnly date) => x.OutDoc is { } o && o.DocDate <= date;
                decimal Cost(AssetState x, DateOnly date) => OutBy(x, date) ? 0 : x.CostAt(date);
                decimal Accumulated(AssetState x, DateOnly date) => OutBy(x, date) ? 0 : x.AccumulatedAt(date);
                decimal OutInRange(AssetState x, bool cost) => x.OutDoc is { } o && o.DocDate >= from && o.DocDate <= to ? (cost ? o.OutCost : o.OutAccumulated)!.Value : 0;
                var facts = states.Where(x => x.CostAt(to) > 0 && !OutBy(x, before)).ToList();
                var rows = ReportBuilder.TwoLevel(facts, x => x.Asset.GroupId, Group, x => x.Asset.Id, id => Title(facts.First(x => x.Asset.Id == id)),
                [
                    new Measure<AssetState>("cost0", x => x.Sum(a => Cost(a, before))),
                    new("add", x => x.Sum(a => Cost(a, to) + OutInRange(a, true) - Cost(a, before))),
                    new("out", x => x.Sum(a => OutInRange(a, true))),
                    new("cost1", x => x.Sum(a => Cost(a, to))),
                    new("acc0", x => x.Sum(a => Accumulated(a, before))),
                    new("depr", x => x.Sum(a => Accumulated(a, to) + OutInRange(a, false) - Accumulated(a, before))),
                    new("accout", x => x.Sum(a => OutInRange(a, false))),
                    new("acc1", x => x.Sum(a => Accumulated(a, to))),
                    new("book", x => x.Sum(a => Cost(a, to) - Accumulated(a, to))),
                ], id => id);
                return new ReportTable("جدول گردش دارایی‌های ثابت", range,
                [
                    new("title", "نوع / دارایی"), new("cost0", "ابتدای دوره", ReportColumnKind.Amount, "بهای تمام‌شده"), new("add", "افزایش", ReportColumnKind.Amount, "بهای تمام‌شده"),
                    new("out", "کاهش", ReportColumnKind.Amount, "بهای تمام‌شده"), new("cost1", "پایان دوره", ReportColumnKind.Amount, "بهای تمام‌شده"),
                    new("acc0", "ابتدای دوره", ReportColumnKind.Amount, "استهلاک انباشته"), new("depr", "استهلاک دوره", ReportColumnKind.Amount, "استهلاک انباشته"),
                    new("accout", "کاهش", ReportColumnKind.Amount, "استهلاک انباشته"), new("acc1", "پایان دوره", ReportColumnKind.Amount, "استهلاک انباشته"),
                    new("book", "ارزش دفتری", ReportColumnKind.Amount),
                ], rows, true, "به تفکیک دارایی");
            }
            case "centers":
            {
                var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
                var assets = states.ToDictionary(x => x.Asset.Id);
                var lines = (await db.Runs.AsNoTracking().Where(r => r.EndDate >= from && r.EndDate <= to).SelectMany(r => r.Lines).ToListAsync(ct))
                    .Where(l => assets.ContainsKey(l.AssetId) && (f.CenterId is null || l.CenterId == f.CenterId)).ToList();
                return new ReportTable("استهلاک مراکز هزینه", range, [new("title", "مرکز هزینه / دارایی"), new("months", "ماه محاسبه‌شده", ReportColumnKind.Number, Sum: false), new("amount", "استهلاک", ReportColumnKind.Amount)],
                    ReportBuilder.TwoLevel(lines, l => l.CenterId, c => centers.GetValueOrDefault(c, "?"), l => l.AssetId, a => Title(assets[a]),
                        [new Measure<DepreciationLine>("months", x => (decimal)x.GroupBy(l => l.AssetId).Max(g => g.Sum(l => l.Months))), new("amount", x => x.Sum(l => l.Amount))]), ChildTitle: "به تفکیک دارایی");
            }
            case "events":
            {
                var personIds = states.SelectMany(x => x.Docs).Select(d => d.PersonId).OfType<int>().Distinct().ToList();
                var persons = await db.Persons.Where(p => personIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
                var rows = states.SelectMany(x => x.Docs.Where(d => d.Kind != AssetDocKind.Move && d.DocDate >= from && d.DocDate <= to).Select(d => (Asset: x, Doc: d)))
                    .OrderBy(x => x.Doc.DocDate).ThenBy(x => x.Doc.DocNo).Select(x => new ReportRow(new Dictionary<string, object?>
                    {
                        ["date"] = PersianDate.ToPersian(x.Doc.DocDate), ["kind"] = AssetTitles.Of(x.Doc.Kind), ["title"] = Title(x.Asset), ["group"] = Group(x.Asset.Asset.GroupId),
                        ["person"] = x.Doc.PersonId is int p ? persons.GetValueOrDefault(p) : null,
                        ["cost"] = x.Doc.Kind is AssetDocKind.Acquire or AssetDocKind.Improve ? x.Doc.Amount : null,
                        ["price"] = x.Doc.Kind == AssetDocKind.Sale ? x.Doc.Amount : null, ["book"] = x.Doc.IsOut ? x.Doc.OutCost - x.Doc.OutAccumulated : null, ["gain"] = x.Doc.IsOut ? x.Doc.Gain : null,
                    })).ToList();
                return new ReportTable("خرید، مخارج و خروج دارایی", range,
                [
                    new("date", "تاریخ", ReportColumnKind.Code), new("kind", "رویداد"), new("title", "دارایی"), new("group", "نوع دارایی"), new("person", "فروشنده / خریدار"),
                    new("cost", "بهای تحصیل یا مخارج", ReportColumnKind.Amount), new("price", "مبلغ فروش", ReportColumnKind.Amount), new("book", "ارزش دفتری خروج", ReportColumnKind.Amount), new("gain", "سود (زیان)", ReportColumnKind.Amount),
                ], rows, true);
            }
            case "ledger":
            {
                // کنترل با دفتر روی همه نوع‌هاست؛ چند نوع ممکن است یک معین داشته باشند
                var all = f.GroupId is null ? states : await AssetBook.LoadAsync(db, null, ct);
                var inUse = all.Where(x => x.OutDoc is not { } o || o.DocDate > to).ToList();
                var sums = new Dictionary<int, decimal>();
                foreach (var g in groups.Values) { sums.TryAdd(g.AssetAccountId, 0); if (g.AccumulatedAccountId is int a) sums.TryAdd(a, 0); }
                foreach (var x in inUse)
                {
                    var g = groups[x.Asset.GroupId];
                    sums[g.AssetAccountId] += x.CostAt(to);
                    if (g.AccumulatedAccountId is int a) sums[a] -= x.AccumulatedAt(to);
                }
                var ledger = await db.LedgerBalancesAsync(sums.Keys, to, ct);
                var accounts = await db.Accounts.Where(a => sums.Keys.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
                return new ReportTable("کنترل دارایی ثابت با دفتر", at,
                    [new("code", "کد معین", ReportColumnKind.Code), new("title", "معین"), new("register", "طبق دارایی‌ها", ReportColumnKind.Amount), new("ledger", "طبق دفتر", ReportColumnKind.Amount), new("diff", "اختلاف", ReportColumnKind.Amount)],
                    sums.Select(x => (Account: accounts.GetValueOrDefault(x.Key), Register: x.Value, Ledger: ledger.GetValueOrDefault(x.Key))).Where(x => x.Register != 0 || x.Ledger != 0).OrderBy(x => x.Account?.Code)
                        .Select(x => new ReportRow(new Dictionary<string, object?> { ["code"] = x.Account?.Code, ["title"] = x.Account?.Title, ["register"] = x.Register, ["ledger"] = x.Ledger, ["diff"] = x.Register - x.Ledger })).ToList());
            }
            default:
            {
                var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
                var facts = states.Where(x => x.CostAt(to) > 0 && (x.OutDoc is not { } o || o.DocDate > to) && (f.CenterId is null || x.CenterAt(to) == f.CenterId)).ToList();
                var rows = ReportBuilder.TwoLevel(facts, x => x.Asset.GroupId, Group, x => x.Asset.Id, id => Title(facts.First(x => x.Asset.Id == id)),
                [
                    new Measure<AssetState>("count", x => (decimal)x.Count),
                    new("center", x => x.Count == 1 && x[0].CenterAt(to) is int c ? centers.GetValueOrDefault(c) : null),
                    new("date", x => x.Count == 1 ? PersianDate.ToPersian(x[0].Docs[0].DocDate) : null),
                    new("cost", x => x.Sum(a => a.CostAt(to))), new("acc", x => x.Sum(a => a.AccumulatedAt(to))), new("book", x => x.Sum(a => a.CostAt(to) - a.AccumulatedAt(to))),
                ], id => id);
                return new ReportTable("صورت دارایی‌های ثابت", at,
                [
                    new("title", "نوع / دارایی"), new("count", "تعداد", ReportColumnKind.Number), new("center", "مرکز هزینه"), new("date", "تاریخ تحصیل", ReportColumnKind.Code),
                    new("cost", "بهای تمام‌شده", ReportColumnKind.Amount), new("acc", "استهلاک انباشته", ReportColumnKind.Amount), new("book", "ارزش دفتری", ReportColumnKind.Amount),
                ], rows, ChildTitle: "به تفکیک دارایی");
            }
        }
    }
}

public static class AssetTitles
{
    public static string Of(AssetDocKind kind) => kind switch
    {
        AssetDocKind.Acquire => "تحصیل",
        AssetDocKind.Improve => "مخارج بعدی",
        AssetDocKind.Move => "جابه‌جایی",
        AssetDocKind.Sale => "فروش",
        AssetDocKind.Returned => "برگشت به فروشنده",
        _ => "کنارگذاری"
    };
}

/// <summary>ماه‌های گذشته‌ای که استهلاکشان محاسبه نشده است.</summary>
public class AssetReminders(IAssetsDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Depreciation = "ast.depreciation", InStock = "ast.instock";

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(AssetPermissions.DepreciationRun)) yield return new(Depreciation, "استهلاک محاسبه‌نشده ماه‌های گذشته");
            if (access.Has(AssetPermissions.Events)) yield return new(InStock, "دارایی خریداری‌شده و تحویل‌نشده");
        }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var result = new List<Reminder>();
        if (access.Has(AssetPermissions.Events) && await db.Assets.CountAsync(a => a.Status == AssetStatus.InStock, ct) is > 0 and var waiting)
            result.Add(new Reminder(InStock, $"{waiting} کارت اموال در انبار منتظر تحویل و بهره‌برداری است.", "/assets?stock=true"));
        if (access.Has(AssetPermissions.DepreciationRun)) result.AddRange(await DepreciationAsync(ct));
        return result;
    }

    private async Task<List<Reminder>> DepreciationAsync(CancellationToken ct)
    {
        var states = await AssetBook.LoadAsync(db, null, ct);
        var first = states.Where(s => s.Asset.Status == AssetStatus.InUse && s.Asset.Method != DepreciationMethod.None && s.Accumulated + s.Asset.SalvageValue < AssetBook.Cost(s.Docs))
            .Select(s => s.NextMonth).DefaultIfEmpty(int.MaxValue).Min();
        if (first == int.MaxValue) return [];
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var last = await db.Runs.Select(r => (DateOnly?)r.EndDate).MaxAsync(ct) ?? DateOnly.MinValue;
        var months = (await db.Periods.Where(p => p.IsOpen && p.EndDate < today && p.StartDate > last).Select(p => p.EndDate).ToListAsync(ct)).Count(d => PersianMonth.Of(d) >= first);
        return months == 0 ? [] : [new Reminder(Depreciation, $"استهلاک {months} ماه گذشته محاسبه نشده است.", "/assets/depreciation", true)];
    }
}
