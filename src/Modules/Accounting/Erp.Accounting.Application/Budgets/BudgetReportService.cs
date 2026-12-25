using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.Budgets;
using Erp.Accounting.Domain.ChartOfAccounts;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Budgets;

/// <param name="ToPeriod">تا پایان این دوره سال.</param>
/// <param name="OverOnly">فقط هزینه‌های بیش از بودجه و درآمدهای کمتر از بودجه.</param>
public sealed record BudgetReportRequest(string Type, int BudgetId, byte ToPeriod = 12, int? CenterId = null, bool OverOnly = false);

/// <summary>گزارش‌های بودجه و عملکرد؛ عملکرد از سندهای موقت و دائم، بی افتتاحیه و بستن سال.</summary>
public class BudgetReportService(IAccountingDbContext db, IAccessControl access)
{
    public static readonly (string Key, string Title, string Help)[] Types =
    [
        ("accounts", "بودجه و عملکرد، به تفکیک حساب", "هر حساب کل با ردیف‌های بودجه‌اش."),
        ("centers", "بودجه و عملکرد، به تفکیک مرکز هزینه", "هر مرکز با ردیف‌هایش؛ ردیف بی‌مرکز در «بدون مرکز» می‌آید."),
        ("monthly", "ماه به ماه", "درآمد و هزینه بودجه‌شده در برابر عملکرد هر ماه."),
        ("unbudgeted", "خارج از بودجه", "درآمد و هزینه‌ای که هیچ ردیف بودجه‌ای ندارد."),
    ];

    public async Task<ReportTable> RunAsync(BudgetReportRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetReport);
        if (r.ToPeriod is < 1 or > Budget.Months) throw new DomainException("ماه گزارش معتبر نیست.");
        var budget = await db.Budgets.AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == r.BudgetId, ct) ?? throw new DomainException("بودجه‌ای انتخاب نشده یا پیدا نشد.");
        access.DemandScope(ScopeKind.FiscalYear, budget.FiscalYearId);
        var year = await db.FiscalYears.AsNoTracking().Include(y => y.Periods).FirstAsync(y => y.Id == budget.FiscalYearId, ct);
        var periods = year.Periods.OrderBy(p => p.PeriodNo).Select(p => p.Title).ToList();

        var book = await BudgetBook.LoadAsync(db, budget, ct);
        // فقط گردش سود و زیانی بی‌ردیف «خارج از بودجه» است؛ باقی از کلِ حسابی آمده که یک معینش بودجه دارد
        var rest = book.Fill(await book.SumsAsync(db, ct)).Where(s => book.Chart.SideOf(s.AccountId) != BudgetSide.Other).ToList();
        var names = await BudgetNames.LoadAsync(db, book.Chart, book.Lines.SelectMany(l => new[] { l.Key.FactorId, l.Key.CenterId }).Concat(rest.SelectMany(s => new[] { s.FactorId, s.CenterId })).Append(r.CenterId), ct);
        var subtitle = new List<string> { $"{budget.Title}، سال مالی {year.Title}" };
        if (budget.Status != BudgetStatus.Approved) subtitle.Add(budget.Status == BudgetStatus.Draft ? "این بودجه هنوز تصویب نشده است." : "این بودجه بایگانی شده است.");
        if (r.CenterId is not null) subtitle.Add($"مرکز هزینه: {names.Detail(r.CenterId)}");
        var lines = book.Lines.Where(l => r.CenterId is null || l.Key.CenterId == r.CenterId).ToList();
        rest = rest.Where(s => r.CenterId is null || s.CenterId == r.CenterId).ToList();
        return r.Type switch
        {
            "accounts" or "centers" => Performance(r, book, lines, names, subtitle, periods),
            "monthly" => Monthly(book, lines, rest, subtitle, periods),
            "unbudgeted" => Unbudgeted(r, book, rest, names, subtitle, periods),
            _ => throw new DomainException("گزارش پیدا نشد.")
        };
    }

    private sealed record Sums(decimal Original, decimal Year, decimal ToDate, decimal Actual)
    {
        public static readonly Sums Zero = new(0, 0, 0, 0);
        public static Sums operator +(Sums a, Sums b) => new(a.Original + b.Original, a.Year + b.Year, a.ToDate + b.ToDate, a.Actual + b.Actual);
        public static Sums operator -(Sums a, Sums b) => new(a.Original - b.Original, a.Year - b.Year, a.ToDate - b.ToDate, a.Actual - b.Actual);
    }

    public static string? SideTitle(BudgetSide side) => side switch
    {
        BudgetSide.Income => "درآمد", BudgetSide.IncomeCut => "کاهنده درآمد", BudgetSide.Cost => "هزینه", BudgetSide.CostCut => "کاهنده هزینه", _ => "دارایی و بدهی"
    };

    private static string? Join(params string?[] parts) => string.Join("، ", parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } t ? t : null;

    private static ReportTable Performance(BudgetReportRequest r, BudgetBook book, List<BudgetBook.Line> lines, BudgetNames names, List<string> subtitle, List<string> periods)
    {
        subtitle.Add($"تا پایان {periods[r.ToPeriod - 1]}");
        subtitle.Add("انحراف مثبت یعنی به نفع شرکت: هزینه کمتر یا درآمد بیشتر از بودجه.");
        Sums Of(BudgetBook.Line l) => new(l.Source.Amounts.Sum(), l.Final.Sum(), l.Final.Take(r.ToPeriod).Sum(), l.Actual.Take(r.ToPeriod).Sum());
        static decimal Good(int sign, Sums s) => sign * (s.ToDate - s.Actual);
        static ReportRow Row(string? code, string title, int sign, Sums s, List<ReportRow>? children = null) => new(new Dictionary<string, object?>
        {
            ["code"] = code, ["title"] = title, ["original"] = s.Original, ["year"] = s.Year, ["budget"] = s.ToDate, ["actual"] = s.Actual, ["variance"] = Good(sign, s),
            ["pct"] = ReportBuilder.Percent(s.Actual, s.ToDate), ["left"] = s.Year - s.Actual,
        }, children);

        var chart = book.Chart;
        var byCenter = r.Type == "centers";
        var shown = lines.Where(l => !r.OverOnly || Good(l.Sign, Of(l)) < 0).ToList();
        int? General(int? account) => chart.Find(account) is not { } a ? null : a.Level == AccountLevel.General ? a.Id : a.ParentId;
        string Title(BudgetBook.Line l) => byCenter
            ? Join(names.Account(l.Key.AccountId), names.Detail(l.Key.FactorId), l.Source.Description) ?? "همه هزینه‌های مرکز"
            : Join(chart.Find(l.Key.AccountId) is { Level: AccountLevel.Subsidiary } a ? $"{a.Code} {a.Title}" : null, names.Detail(l.Key.CenterId), names.Detail(l.Key.FactorId), l.Source.Description) ?? "همه";
        // درآمد، هزینه و کاهنده‌ها جدا جمع می‌شوند؛ جمع دو جهت معنی ندارد
        var rows = shown.GroupBy(l => (Id: byCenter ? l.Key.CenterId : General(l.Key.AccountId), l.Side))
            .Select(g => (g.Key.Side, g.First().Sign, Code: byCenter ? names.DetailCode(g.Key.Id) : chart.Find(g.Key.Id)?.Code, Lines: g.ToList(),
                Title: byCenter ? (names.Detail(g.Key.Id) ?? "بدون مرکز") + (g.Key.Side == BudgetSide.Cost ? "" : $" ({SideTitle(g.Key.Side)})") : chart.Find(g.Key.Id)?.Title ?? "بدون حساب (فقط مرکز یا عامل)"))
            .OrderBy(g => g.Code is null).ThenBy(g => g.Code, StringComparer.Ordinal).ThenBy(g => g.Side)
            .Select(g => Row(g.Code, g.Title, g.Sign, g.Lines.Aggregate(Sums.Zero, (s, l) => s + Of(l)), g.Lines.Select(l => Row(null, Title(l), l.Sign, Of(l))).ToList())).ToList();
        if (!r.OverOnly)
        {
            Sums Total(Func<BudgetSide, decimal, decimal> share) => shown.Aggregate(Sums.Zero, (s, l) => { var o = Of(l); return s + new Sums(share(l.Side, o.Original), share(l.Side, o.Year), share(l.Side, o.ToDate), share(l.Side, o.Actual)); });
            var (income, cost) = (Total(BudgetSides.Income), Total(BudgetSides.Cost));
            if (income != Sums.Zero) rows.Add(Row(null, "جمع درآمد (منهای برگشت و تخفیف)", -1, income));
            if (cost != Sums.Zero) rows.Add(Row(null, "جمع هزینه‌ها", 1, cost));
            if (income != Sums.Zero && cost != Sums.Zero) rows.Add(Row(null, "سود (زیان)", -1, income - cost));
        }
        const string YearGroup = "بودجه سال", DateGroup = "تا این ماه";
        return new ReportTable(Types.First(t => t.Key == r.Type).Title, subtitle,
            [new("title", byCenter ? "مرکز هزینه / ردیف بودجه" : "حساب کل / ردیف بودجه"), new("code", "کد", ReportColumnKind.Code),
             new("original", "اولیه", ReportColumnKind.Amount, YearGroup), new("year", "نهایی", ReportColumnKind.Amount, YearGroup),
             new("budget", "بودجه", ReportColumnKind.Amount, DateGroup), new("actual", "عملکرد", ReportColumnKind.Amount, DateGroup),
             new("variance", "انحراف", ReportColumnKind.Amount, DateGroup), new("pct", "درصد تحقق", ReportColumnKind.Percent, DateGroup),
             new("left", "مانده سال", ReportColumnKind.Amount)],
            rows, true, "ردیف‌های بودجه", Totals: new Dictionary<string, object?>()); // جمع‌ها ردیف‌های آخرند
    }

    private static ReportTable Monthly(BudgetBook book, List<BudgetBook.Line> lines, List<BudgetSum> rest, List<string> subtitle, List<string> periods)
    {
        subtitle.Add("عملکرد، درآمد و هزینه خارج از بودجه را هم دارد تا با سود و زیان بخواند.");
        var rows = periods.Select((title, m) =>
        {
            decimal Budgeted(Func<BudgetSide, decimal, decimal> share) => lines.Sum(l => share(l.Side, l.Final[m]));
            decimal Actual(Func<BudgetSide, decimal, decimal> share) => lines.Sum(l => share(l.Side, l.Actual[m]))
                + rest.Where(s => s.PeriodNo == m + 1).Sum(s => share(book.Chart.SideOf(s.AccountId), book.Chart.IsCredit(s.AccountId) ? -s.Net : s.Net));
            var (bi, ai, bc, ac) = (Budgeted(BudgetSides.Income), Actual(BudgetSides.Income), Budgeted(BudgetSides.Cost), Actual(BudgetSides.Cost));
            return new ReportRow(new Dictionary<string, object?>
            {
                ["month"] = title, ["incomeB"] = bi, ["incomeA"] = ai, ["costB"] = bc, ["costA"] = ac, ["pct"] = ReportBuilder.Percent(ac, bc), ["profitB"] = bi - bc, ["profitA"] = ai - ac
            });
        }).ToList();
        return new ReportTable("بودجه و عملکرد ماه به ماه", subtitle,
            [new("month", "ماه"), new("incomeB", "بودجه", ReportColumnKind.Amount, "درآمد"), new("incomeA", "عملکرد", ReportColumnKind.Amount, "درآمد"),
             new("costB", "بودجه", ReportColumnKind.Amount, "هزینه"), new("costA", "عملکرد", ReportColumnKind.Amount, "هزینه"), new("pct", "درصد تحقق", ReportColumnKind.Percent, "هزینه"),
             new("profitB", "بودجه", ReportColumnKind.Amount, "سود (زیان)"), new("profitA", "عملکرد", ReportColumnKind.Amount, "سود (زیان)")],
            rows, true, Chart: new ReportChart("هزینه", "month", "costB", "costA"));
    }

    private static ReportTable Unbudgeted(BudgetReportRequest r, BudgetBook book, List<BudgetSum> rest, BudgetNames names, List<string> subtitle, List<string> periods)
    {
        subtitle.Add($"تا پایان {periods[r.ToPeriod - 1]}؛ اگر باید بودجه داشته باشد، ردیفش را به بودجه اضافه و با متمم رقمش را بدهید.");
        static ReportRow Row(string? code, string title, string? kind, decimal amount, List<ReportRow>? children = null) => new(new Dictionary<string, object?> { ["code"] = code, ["title"] = title, ["kind"] = kind, ["amount"] = amount }, children);
        var rows = rest.Where(s => s.PeriodNo <= r.ToPeriod).GroupBy(s => s.AccountId).Select(g =>
        {
            var a = book.Chart[g.Key];
            var sign = book.Chart.IsCredit(a.Id) ? -1 : 1;
            var children = g.GroupBy(s => (s.CenterId, s.FactorId)).Select(x => Row(null, Join(names.Detail(x.Key.CenterId), names.Detail(x.Key.FactorId)) ?? "بدون مرکز و عامل", null, sign * x.Sum(s => s.Net)))
                .Where(x => (decimal)x["amount"]! != 0).OrderByDescending(x => (decimal)x["amount"]!).ToList();
            return Row(a.Code, a.Title, SideTitle(book.Chart.SideOf(a.Id)), sign * g.Sum(s => s.Net), children);
        }).Where(x => (decimal)x["amount"]! != 0).OrderBy(x => (string)x["code"]!, StringComparer.Ordinal).ToList();
        return new ReportTable("درآمد و هزینه خارج از بودجه", subtitle,
            [new("title", "معین / مرکز و عامل"), new("code", "کد", ReportColumnKind.Code), new("kind", "نوع"), new("amount", "مبلغ", ReportColumnKind.Amount, Sum: false)], rows, false, "مرکز و عامل");
    }
}
