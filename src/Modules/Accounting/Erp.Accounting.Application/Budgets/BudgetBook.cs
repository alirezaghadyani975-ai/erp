using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.Budgets;
using Erp.Accounting.Domain.ChartOfAccounts;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Budgets;

/// <summary>گردش سندهای موقت و دائم برای بودجه (fin.vBudgetMoves)؛ فقط‌خواندنی.</summary>
public sealed class BudgetMoveRef
{
    public long LineId { get; init; }
    public long VoucherId { get; init; }
    public short FiscalYearId { get; init; }
    public byte PeriodNo { get; init; }
    public int AccountId { get; init; }
    public int GeneralId { get; init; }
    public int GroupId { get; init; }
    public int? FactorId { get; init; }
    public int? CenterId { get; init; }
    /// <summary>بدهکار منهای بستانکار.</summary>
    public decimal Net { get; init; }
}

/// <summary>جمع گردش یک ترکیب حساب، عامل و مرکز در یک دوره.</summary>
public sealed record BudgetSum(int AccountId, int GeneralId, int? FactorId, int? CenterId, byte PeriodNo, decimal Net);

/// <summary>جای یک ردیف در سود و زیان؛ رقم همه مثبت است و کاهنده‌ها از جمع کم می‌شوند تا «درآمد − هزینه» همان سود باشد.</summary>
public enum BudgetSide : byte
{
    Income = 1,
    /// <summary>برگشت و تخفیف فروش.</summary>
    IncomeCut = 2,
    Cost = 3,
    /// <summary>جذب مواد، دستمزد و سربار تولید.</summary>
    CostCut = 4,
    /// <summary>دارایی، بدهی و حقوق مالکانه.</summary>
    Other = 5
}

public static class BudgetSides
{
    /// <summary>سهم در جمع درآمد.</summary>
    public static decimal Income(this BudgetSide side, decimal amount) => side switch { BudgetSide.Income => amount, BudgetSide.IncomeCut => -amount, _ => 0 };
    /// <summary>سهم در جمع هزینه.</summary>
    public static decimal Cost(this BudgetSide side, decimal amount) => side switch { BudgetSide.Cost => amount, BudgetSide.CostCut => -amount, _ => 0 };
}

/// <summary>حساب‌ها برای بودجه: کدام طرف حساب «مصرف بودجه» است.</summary>
public sealed class BudgetChart
{
    public sealed record Node(int Id, int? ParentId, AccountLevel Level, string Code, string Title, AccountNature? Nature, AccountType? Type, bool IsActive);

    private readonly Dictionary<int, Node> _all;
    private readonly ILookup<int?, Node> _children;

    private BudgetChart(List<Node> all) => (_all, _children) = (all.ToDictionary(a => a.Id), all.ToLookup(a => a.ParentId));

    public static async Task<BudgetChart> LoadAsync(IAccountingDbContext db, CancellationToken ct) =>
        new(await db.Accounts.AsNoTracking().Select(a => new Node(a.Id, a.ParentId, a.Level, a.Code, a.Title, a.Nature, a.Type, a.IsActive)).ToListAsync(ct));

    public Node this[int id] => _all[id];
    public Node? Find(int? id) => id is int i ? _all.GetValueOrDefault(i) : null;
    public IEnumerable<Node> All => _all.Values;
    public string GroupCode(int id) { var n = _all[id]; while (n.ParentId is int p) n = _all[p]; return n.Code; }

    /// <summary>درآمد، بدهی و حقوق مالکانه: بودجه با گردش بستانکار پر می‌شود. معین ماهیت خودش را دارد (تخفیف فروش بدهکار است) و کل از معین‌هایش.</summary>
    public bool IsCredit(int? accountId)
    {
        if (Find(accountId) is not { } a) return false; // ردیف فقط مرکز یا عامل = هزینه
        if (a.Level == AccountLevel.Subsidiary && a.Nature is AccountNature.Debit or AccountNature.Credit) return a.Nature == AccountNature.Credit;
        if (a.Level == AccountLevel.General && _children[a.Id].ToList() is { Count: > 0 } subs && subs.All(s => s.Nature == AccountNature.Debit)) return false;
        return GroupCode(a.Id) is "3" or "4" or "5" or "6";
    }

    public BudgetSide SideOf(int? accountId) => accountId is not int id ? BudgetSide.Cost : (GroupCode(id), IsCredit(id)) switch
    {
        ("6", true) => BudgetSide.Income, ("6", false) => BudgetSide.IncomeCut, ("7" or "8", false) => BudgetSide.Cost, ("7" or "8", true) => BudgetSide.CostCut, _ => BudgetSide.Other
    };
}

/// <summary>بودجه با رقم نهایی هر ردیف (اولیه + اصلاحیه‌های تأییدشده) و جور کردن گردش‌ها با ردیف‌ها.</summary>
public sealed class BudgetBook
{
    public sealed class Line
    {
        public required BudgetLine Source { get; init; }
        public required decimal[] Changes { get; init; }
        /// <summary>1 = گردش بدهکار (هزینه، دارایی)، −1 = گردش بستانکار (درآمد).</summary>
        public required int Sign { get; init; }
        public required BudgetSide Side { get; init; }
        public decimal[] Actual { get; } = new decimal[Budget.Months];
        public decimal[] Final => Source.Amounts.Zip(Changes, (a, b) => a + b).ToArray();
        public BudgetKey Key => Source.Key;
    }

    public required Budget Budget { get; init; }
    public required BudgetChart Chart { get; init; }
    public required List<Line> Lines { get; init; }

    /// <param name="budget">با ردیف‌هایش.</param>
    public static async Task<BudgetBook> LoadAsync(IAccountingDbContext db, Budget budget, CancellationToken ct)
    {
        var chart = await BudgetChart.LoadAsync(db, ct);
        var changes = (await db.BudgetChanges.AsNoTracking().Where(c => c.BudgetId == budget.Id && c.Status == BudgetChangeStatus.Approved).SelectMany(c => c.Lines)
            .GroupBy(l => new { l.BudgetLineId, l.PeriodNo }).Select(g => new { g.Key.BudgetLineId, g.Key.PeriodNo, Amount = g.Sum(l => l.Amount) }).ToListAsync(ct)).ToLookup(c => c.BudgetLineId);
        return new BudgetBook
        {
            Budget = budget, Chart = chart,
            Lines = budget.Lines.OrderBy(l => l.RowNo).Select(l =>
            {
                var months = new decimal[Budget.Months];
                foreach (var c in changes[l.Id]) months[c.PeriodNo - 1] += c.Amount;
                return new Line { Source = l, Changes = months, Sign = chart.IsCredit(l.AccountId) ? -1 : 1, Side = chart.SideOf(l.AccountId) };
            }).ToList()
        };
    }

    public Line? Match(int accountId, int? generalId, int? factorId, int? centerId) => BudgetMath.Match(Lines, l => l.Key, accountId, generalId, factorId, centerId);

    /// <summary>جمع گردش‌ها را به ردیف‌ها می‌رساند؛ گردش بی‌ردیف برمی‌گردد.</summary>
    public List<BudgetSum> Fill(IEnumerable<BudgetSum> sums)
    {
        var rest = new List<BudgetSum>();
        foreach (var s in sums)
            if (Match(s.AccountId, s.GeneralId, s.FactorId, s.CenterId) is { } line) line.Actual[s.PeriodNo - 1] += line.Sign * s.Net;
            else rest.Add(s);
        return rest;
    }

    /// <summary>جمع گردش سال به تفکیک حساب، عامل، مرکز و دوره؛ فقط سود و زیان و حساب‌هایی که خودشان ردیف بودجه دارند.</summary>
    public async Task<List<BudgetSum>> SumsAsync(IAccountingDbContext db, CancellationToken ct)
    {
        var accounts = Lines.Select(l => l.Source.AccountId).OfType<int>().Distinct().ToList();
        var groups = Chart.All.Where(a => a.Level == AccountLevel.Group && a.Code is "6" or "7" or "8").Select(a => a.Id).ToList();
        var year = Budget.FiscalYearId;
        return await SumAsync(db.BudgetMoves.Where(m => m.FiscalYearId == year && (groups.Contains(m.GroupId) || accounts.Contains(m.AccountId) || accounts.Contains(m.GeneralId))), ct);
    }

    public static Task<List<BudgetSum>> SumAsync(IQueryable<BudgetMoveRef> moves, CancellationToken ct) =>
        moves.GroupBy(m => new { m.AccountId, m.GeneralId, m.FactorId, m.CenterId, m.PeriodNo })
            .Select(g => new BudgetSum(g.Key.AccountId, g.Key.GeneralId, g.Key.FactorId, g.Key.CenterId, g.Key.PeriodNo, g.Sum(m => m.Net))).ToListAsync(ct);
}

/// <summary>نام خواندنی ردیف‌های بودجه.</summary>
public sealed class BudgetNames(BudgetChart chart, Dictionary<int, (string Code, string Title)> details)
{
    public static async Task<BudgetNames> LoadAsync(IAccountingDbContext db, BudgetChart chart, IEnumerable<int?> detailIds, CancellationToken ct)
    {
        var ids = detailIds.OfType<int>().Distinct().ToList();
        return new BudgetNames(chart, (await db.DetailAccounts.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.Code, d.Title }).ToListAsync(ct)).ToDictionary(d => d.Id, d => (d.Code, d.Title)));
    }

    public string? Account(int? id) => chart.Find(id) is { } a ? $"{a.Code} {a.Title}" : null;
    public string? Detail(int? id) => id is int i ? details.TryGetValue(i, out var d) ? d.Title : "؟" : null;
    public string? DetailCode(int? id) => id is int i && details.TryGetValue(i, out var d) ? d.Code : null;
    public string Of(BudgetKey k) => string.Join("، ", new[] { Account(k.AccountId), Detail(k.CenterId), Detail(k.FactorId) }.Where(x => x is not null));
}
