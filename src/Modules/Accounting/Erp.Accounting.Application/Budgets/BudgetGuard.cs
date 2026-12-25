using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.Budgets;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Budgets;

/// <summary>
/// کنترل بودجه مصوب سال هنگام ثبت سند (خودکار یا موقت کردن سند دستی): اگر همین سند خرج ردیفی را از بودجه‌اش بیشتر کند، طبق تنظیم بودجه از کاربر
/// پرسیده یا رد می‌شود؛ دارنده مجوز «خرج بیش از بودجه» می‌تواند تأیید کند. درآمد کنترل نمی‌شود، و سندهای محاسبه‌ای (حقوق، استهلاک، بهای تمام‌شده)
/// هم نه، چون هزینه‌ای است که رخ داده. داخل تراکنش و بعد از SaveChanges صدا زده شود.
/// </summary>
public class BudgetGuard(IAccountingDbContext db, IAccessControl access, Confirmations confirmations)
{
    public sealed record Move(short FiscalYearId, DateOnly Date, int AccountId, int?[] Details, decimal Net);

    private static readonly HashSet<string> CalculatedModules = ["inventory", "payroll"];
    private static readonly HashSet<string> CalculatedDocs = ["ast_depr"];

    public static bool IsCalculated(string sourceModule, string docType) => CalculatedModules.Contains(sourceModule) || CalculatedDocs.Contains(docType);

    /// <summary>گردش سند؛ پیش‌نویس، باطل، افتتاحیه و بستن سال مصرف بودجه نیست.</summary>
    public static List<Move> Of(Voucher? v) => v is null || v.Status is not (VoucherStatus.Temporary or VoucherStatus.Permanent) || v.Type != VoucherType.Normal ? []
        : v.Lines.Select(l => new Move(v.FiscalYearId, v.VoucherDate, l.AccountId, [l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id], l.Debit - l.Credit)).ToList();

    public async Task CheckAsync(IReadOnlyCollection<Move> before, IReadOnlyCollection<Move> after, CancellationToken ct)
    {
        if (after.Count == 0) return; // حذف سند چیزی به خرج اضافه نمی‌کند
        var yearId = after.First().FiscalYearId;
        var budget = await db.Budgets.AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.FiscalYearId == yearId && b.Status == BudgetStatus.Approved && b.Control != BudgetControl.None, ct);
        if (budget is null) return;

        var book = await BudgetBook.LoadAsync(db, budget, ct);
        var periods = await db.FiscalYears.AsNoTracking().Where(y => y.Id == yearId).SelectMany(y => y.Periods).ToListAsync(ct);
        var all = after.Concat(before.Where(m => m.FiscalYearId == yearId).Select(m => m with { Net = -m.Net })).ToList();
        var ids = all.SelectMany(m => m.Details).OfType<int>().Distinct().ToList();
        var dims = await db.DetailAccounts.AsNoTracking().Where(d => ids.Contains(d.Id) && (d.CostNature != null || d.CostFunction != null)).Select(d => new { d.Id, Factor = d.CostNature != null }).ToDictionaryAsync(d => d.Id, d => d.Factor, ct);

        var delta = new Dictionary<BudgetBook.Line, decimal[]>();
        var free = new Dictionary<BudgetKey, decimal>(); // هزینه بی‌ردیف
        foreach (var m in all)
        {
            int? Dim(bool factor) => m.Details.FirstOrDefault(d => d is int i && dims.TryGetValue(i, out var f) && f == factor);
            var key = new BudgetKey(m.AccountId, Dim(true), Dim(false));
            var line = book.Match(m.AccountId, book.Chart[m.AccountId].ParentId, key.FactorId, key.CenterId);
            if (line is null && budget.ControlUnbudgeted && book.Chart.SideOf(m.AccountId) == BudgetSide.Cost) free[key] = free.GetValueOrDefault(key) + m.Net;
            if (line is not { Sign: 1 } || periods.FirstOrDefault(p => p.Contains(m.Date)) is not { } period) continue;
            if (!delta.TryGetValue(line, out var months)) delta[line] = months = new decimal[Budget.Months];
            months[period.PeriodNo - 1] += m.Net;
        }

        var over = new List<(BudgetBook.Line Line, int Month, decimal Limit, decimal Spent)>();
        foreach (var (line, months) in delta.Where(d => BudgetMath.Cumulate(d.Value).Any(x => x > 0)))
        {
            // همه گردش‌هایی که می‌توانند به این ردیف برسند؛ ردیف دقیق‌تر سهم خودش را برمی‌دارد
            var k = line.Key;
            var moves = db.BudgetMoves.Where(m => m.FiscalYearId == yearId);
            if (k.AccountId is int a) moves = moves.Where(m => m.AccountId == a || m.GeneralId == a);
            if (k.FactorId is int f) moves = moves.Where(m => m.FactorId == f);
            if (k.CenterId is int c) moves = moves.Where(m => m.CenterId == c);
            var spent = new decimal[Budget.Months];
            foreach (var s in await BudgetBook.SumAsync(moves, ct))
                if (ReferenceEquals(book.Match(s.AccountId, s.GeneralId, s.FactorId, s.CenterId), line)) spent[s.PeriodNo - 1] += s.Net;
            if (BudgetMath.Over(budget.Basis, line.Final, spent, months) is { } o) over.Add((line, o.Month, o.Limit, o.Spent));
        }
        var missing = free.Where(f => f.Value > 0).Select(f => f.Key).ToList();
        if (over.Count + missing.Count == 0) return;

        var names = await BudgetNames.LoadAsync(db, book.Chart, over.Select(o => o.Line.Key).Concat(missing).SelectMany(k => new[] { k.FactorId, k.CenterId }), ct);
        var problems = over.Select(o =>
            $"بودجه «{names.Of(o.Line.Key)}» {(budget.Basis == BudgetBasis.Year ? "برای کل سال" : $"تا پایان {periods.FirstOrDefault(p => p.PeriodNo == o.Month)?.Title}")} {o.Limit:#,0} ریال است و با این سند خرجش {o.Spent:#,0} می‌شود ({o.Spent - o.Limit:#,0} بیشتر).")
            .Concat(missing.Select(k => $"«{names.Of(k)}» ردیف بودجه ندارد.")).ToList();
        var text = string.Join("\n", problems.Take(5)) + (problems.Count > 5 ? $"\nو {problems.Count - 5} مورد دیگر." : "");
        if (budget.Control == BudgetControl.Block && !access.Has(AccountingPermissions.BudgetOverride))
            throw new DomainException($"{text}\nطبق تنظیم بودجه «{budget.Title}» ثبت نمی‌شود؛ متمم یا جابه‌جایی بودجه بگیرید، یا کسی که مجوز «خرج بیش از بودجه» دارد ثبتش کند.");
        confirmations.Demand($"budget:{budget.Id}:{string.Join(",", over.Select(o => o.Line.Source.Id).Order())}:{missing.Count}", $"{text}\nباز هم ثبت شود؟");
    }
}
