using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.Budgets;
using Erp.Accounting.Domain.ChartOfAccounts;
using Erp.Accounting.Domain.Details;
using Erp.Accounting.Domain.FiscalYears;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Budgets;

public sealed record BudgetLineRequest(int? AccountId, int? CenterId, int? FactorId, string? Description, List<decimal> Months);

/// <param name="Lines">null = فقط سربرگ (بودجه مصوب).</param>
public sealed record SaveBudgetRequest(short FiscalYearId, string Title, BudgetControl Control, BudgetBasis Basis, string? Description, List<BudgetLineRequest>? Lines, bool ControlUnbudgeted = false);

/// <param name="Revenue">درآمد منهای کاهنده‌هایش، با اصلاحیه‌ها.</param>
/// <param name="Expense">هزینه منهای کاهنده‌هایش.</param>
/// <param name="Other">دارایی و بدهی.</param>
public sealed record BudgetListItemDto(int Id, short FiscalYearId, string Year, string Title, BudgetStatus Status, BudgetControl Control, int LineCount, int ChangeCount, decimal Revenue, decimal Expense, decimal Other, string? ApprovedAt);

/// <param name="Months">رقم اولیه هر ماه.</param>
/// <param name="Final">رقم با اصلاحیه‌های تأییدشده.</param>
public sealed record BudgetLineDto(int Id, int? AccountId, string? Account, int? CenterId, string? Center, int? FactorId, string? Factor, string? Description, List<decimal> Months, List<decimal> Final, BudgetSide Side)
{
    public string Title => string.Join("، ", new[] { Account, Center, Factor }.Where(x => x is not null));
}

public sealed record BudgetDto(int Id, short FiscalYearId, string Year, string Title, BudgetStatus Status, BudgetControl Control, BudgetBasis Basis, string? Description, string? ApprovedAt, List<BudgetLineDto> Lines, List<string> Periods, int ChangeCount, bool ControlUnbudgeted);

/// <summary>گزینه انتخاب در ردیف بودجه؛ کد و عنوان.</summary>
public sealed record BudgetOption(int Id, string Code, string Title, BudgetSide Side = BudgetSide.Cost)
{
    public string Text => $"{Code} {Title}";
}

public sealed record BudgetOptionsDto(List<BudgetOption> Accounts, List<BudgetOption> Centers, List<BudgetOption> Factors);

public enum BudgetDetailLevel : byte { General = 1, Account = 2, Center = 3, Factor = 4 }

/// <param name="Percent">رشد نسبت به عملکرد یا بودجه مبدأ؛ منفی = کاهش.</param>
/// <param name="RoundTo">گرد کردن مبلغ سال هر ردیف (مثلاً یک میلیون ریال)؛ 1 = بی‌گرد کردن.</param>
public sealed record SuggestBudgetRequest(short? SourceYearId, int? SourceBudgetId, decimal Percent, BudgetDetailLevel Level, decimal RoundTo);

/// <summary>تعریف، تصویب و بایگانی بودجه سال.</summary>
public class BudgetService(IAccountingDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IProcessGate gate)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<List<BudgetListItemDto>> ListAsync(CancellationToken ct)
    {
        access.DemandAny(AccountingPermissions.BudgetView, AccountingPermissions.BudgetReport);
        var budgets = await db.Budgets.AsNoTracking().Include(b => b.Lines).ToListAsync(ct);
        var years = await db.FiscalYears.AsNoTracking().ToDictionaryAsync(y => y.Id, y => (y.Title, y.StartDate), ct);
        var chart = await BudgetChart.LoadAsync(db, ct);
        var changes = await db.BudgetChanges.AsNoTracking().GroupBy(c => c.BudgetId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var approved = await db.BudgetChanges.AsNoTracking().Where(c => c.Status == BudgetChangeStatus.Approved).SelectMany(c => c.Lines).GroupBy(l => l.BudgetLineId)
            .Select(g => new { g.Key, Amount = g.Sum(l => l.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Amount, ct);
        return budgets.Where(b => access.CanUse(ScopeKind.FiscalYear, b.FiscalYearId)).OrderByDescending(b => years[b.FiscalYearId].StartDate).ThenBy(b => b.Status == BudgetStatus.Approved ? 0 : 1).ThenByDescending(b => b.Id).Select(b =>
        {
            var sums = b.Lines.Select(l => (Side: chart.SideOf(l.AccountId), Amount: l.Amounts.Sum() + approved.GetValueOrDefault(l.Id))).ToList();
            return new BudgetListItemDto(b.Id, b.FiscalYearId, years[b.FiscalYearId].Title, b.Title, b.Status, b.Control, b.Lines.Count, changes.GetValueOrDefault(b.Id),
                sums.Sum(s => s.Side.Income(s.Amount)), sums.Sum(s => s.Side.Cost(s.Amount)), sums.Where(s => s.Side == BudgetSide.Other).Sum(s => s.Amount), Stamp(b.ApprovedAt));
        }).ToList();
    }

    public async Task<BudgetDto> GetAsync(int id, CancellationToken ct)
    {
        access.DemandAny(AccountingPermissions.BudgetView, AccountingPermissions.BudgetReport);
        var budget = await LoadAsync(id, false, ct);
        var book = await BudgetBook.LoadAsync(db, budget, ct);
        var year = await db.FiscalYears.AsNoTracking().Include(y => y.Periods).FirstAsync(y => y.Id == budget.FiscalYearId, ct);
        var names = await BudgetNames.LoadAsync(db, book.Chart, book.Lines.SelectMany(l => new[] { l.Key.FactorId, l.Key.CenterId }), ct);
        return new BudgetDto(budget.Id, budget.FiscalYearId, year.Title, budget.Title, budget.Status, budget.Control, budget.Basis, budget.Description, Stamp(budget.ApprovedAt),
            book.Lines.Select(l => Dto(l.Source.Id, l.Key, l.Source.Description, l.Source.Amounts, l.Final, book.Chart, names)).ToList(), Periods(year), await db.BudgetChanges.CountAsync(c => c.BudgetId == id, ct), budget.ControlUnbudgeted);
    }

    /// <summary>حساب‌ها (کل و معین)، مراکز و عوامل هزینه برای ردیف بودجه.</summary>
    public async Task<BudgetOptionsDto> OptionsAsync(CancellationToken ct)
    {
        access.DemandAny(AccountingPermissions.BudgetView, AccountingPermissions.BudgetReport);
        var chart = await BudgetChart.LoadAsync(db, ct);
        var details = await db.DetailAccounts.AsNoTracking().Where(d => d.IsActive && (d.CostNature != null || d.CostFunction != null)).OrderBy(d => d.Code).Select(d => new { d.Id, d.Code, d.Title, Factor = d.CostNature != null }).ToListAsync(ct);
        return new BudgetOptionsDto(
            chart.All.Where(a => a.Level != AccountLevel.Group && a.IsActive && chart.GroupCode(a.Id) != "9").OrderBy(a => a.Code, StringComparer.Ordinal).Select(a => new BudgetOption(a.Id, a.Code, a.Title, chart.SideOf(a.Id))).ToList(),
            details.Where(d => !d.Factor).Select(d => new BudgetOption(d.Id, d.Code, d.Title)).ToList(), details.Where(d => d.Factor).Select(d => new BudgetOption(d.Id, d.Code, d.Title)).ToList());
    }

    /// <summary>ردیف‌های پیشنهادی از عملکرد یک سال (فقط سود و زیان) یا از یک بودجه دیگر؛ چیزی ذخیره نمی‌شود.</summary>
    public async Task<List<BudgetLineDto>> SuggestAsync(SuggestBudgetRequest r, CancellationToken ct)
    {
        access.DemandAny(AccountingPermissions.BudgetCreate, AccountingPermissions.BudgetEdit);
        if (r.Percent is < -100 or > 10000) throw new DomainException("درصد رشد معتبر نیست.");
        if (r.RoundTo < 1) throw new DomainException("گرد کردن باید دست‌کم یک ریال باشد.");
        var chart = await BudgetChart.LoadAsync(db, ct);
        List<(BudgetKey Key, string? Description, decimal[] Months)> source;
        if (r.SourceBudgetId is int from)
        {
            var book = await BudgetBook.LoadAsync(db, await LoadAsync(from, false, ct), ct);
            source = book.Lines.Select(l => (l.Key, l.Source.Description, l.Final)).ToList();
        }
        else
        {
            var year = r.SourceYearId ?? throw new DomainException("سال مبنا را انتخاب کنید.");
            access.DemandScope(ScopeKind.FiscalYear, year);
            var groups = chart.All.Where(a => a.Level == AccountLevel.Group && a.Code is "6" or "7" or "8").Select(a => a.Id).ToList();
            var sums = await BudgetBook.SumAsync(db.BudgetMoves.Where(m => m.FiscalYearId == year && groups.Contains(m.GroupId)), ct);
            source = sums.GroupBy(s => new BudgetKey(r.Level == BudgetDetailLevel.General ? s.GeneralId : s.AccountId, r.Level >= BudgetDetailLevel.Factor ? s.FactorId : null, r.Level >= BudgetDetailLevel.Center ? s.CenterId : null)).Select(g =>
            {
                var months = new decimal[Budget.Months];
                var sign = chart.IsCredit(g.Key.AccountId) ? -1 : 1;
                foreach (var s in g) months[s.PeriodNo - 1] += sign * s.Net;
                return (g.Key, (string?)null, months);
            }).ToList();
            if (source.Count == 0) throw new DomainException("سال مبنا گردشی در درآمد و هزینه ندارد.");
        }
        var lines = source.Select(s =>
        {
            var total = Math.Round(s.Months.Sum() * (1 + r.Percent / 100) / r.RoundTo, 0, MidpointRounding.AwayFromZero) * r.RoundTo;
            return (s.Key, s.Description, Months: total <= 0 ? [] : BudgetMath.Spread(total, s.Months));
        }).Where(s => s.Months.Length > 0).ToList();
        var names = await BudgetNames.LoadAsync(db, chart, lines.SelectMany(l => new[] { l.Key.FactorId, l.Key.CenterId }), ct);
        return lines.OrderBy(l => names.Account(l.Key.AccountId) ?? "9", StringComparer.Ordinal).ThenBy(l => names.DetailCode(l.Key.CenterId), StringComparer.Ordinal).ThenBy(l => names.DetailCode(l.Key.FactorId), StringComparer.Ordinal)
            .Select(l => Dto(0, l.Key, l.Description, l.Months, l.Months, chart, names)).ToList();
    }

    public async Task<int> CreateAsync(SaveBudgetRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetCreate);
        access.DemandScope(ScopeKind.FiscalYear, r.FiscalYearId);
        if (!await db.FiscalYears.AnyAsync(y => y.Id == r.FiscalYearId, ct)) throw new DomainException("سال مالی انتخاب نشده یا پیدا نشد.");
        await using var tx = await uow.BeginAsync(ct);
        var budget = new Budget(r.FiscalYearId, user.UserId, Now);
        budget.SetHeader(r.Title, r.Control, r.Basis, r.Description, r.ControlUnbudgeted);
        budget.SetLines(await InputsAsync(r.Lines ?? [], ct));
        db.Budgets.Add(budget);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return budget.Id;
    }

    /// <summary>در بودجه مصوب فقط عنوان، شرح و شیوه کنترل عوض می‌شود. سال مالی بودجه عوض نمی‌شود.</summary>
    public async Task UpdateAsync(int id, SaveBudgetRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetEdit);
        await using var tx = await uow.BeginAsync(ct);
        var budget = await LoadAsync(id, true, ct);
        // شیوه کنترل بودجه مصوب، ثبت هزینه را سست یا سخت می‌کند؛ کار تصویب‌کننده است
        if (budget.Status == BudgetStatus.Approved && (budget.Control != r.Control || budget.Basis != r.Basis || budget.ControlUnbudgeted != r.ControlUnbudgeted)) access.Demand(AccountingPermissions.BudgetApprove);
        budget.SetHeader(r.Title, r.Control, r.Basis, r.Description, r.ControlUnbudgeted);
        if (budget.Status == BudgetStatus.Draft && r.Lines is { } lines) budget.SetLines(await InputsAsync(lines, ct));
        budget.Touch(Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>ردیف تازه بی‌مبلغ در بودجه مصوب، برای گرفتن رقم با متمم یا جابه‌جایی.</summary>
    public async Task<int> AddEmptyLineAsync(int id, BudgetLineRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetEdit);
        var budget = await LoadAsync(id, true, ct);
        var input = (await InputsAsync([r with { Months = [.. new decimal[Budget.Months]] }], ct))[0];
        var line = budget.AddEmptyLine(input.Key, input.Description);
        await db.SaveChangesAsync(ct);
        return line.Id;
    }

    /// <summary>تصویب: بودجه مصوب قبلی همان سال بایگانی می‌شود.</summary>
    public async Task ApproveAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetApprove);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("budget:approve", ct);
        var budget = await LoadAsync(id, true, ct);
        await gate.DemandApprovedAsync("Budget", id, ct);
        foreach (var other in await db.Budgets.Where(b => b.FiscalYearId == budget.FiscalYearId && b.Status == BudgetStatus.Approved && b.Id != id).ToListAsync(ct)) other.Archive();
        await db.SaveChangesAsync(ct); // ایندکس یک بودجه مصوب در سال
        budget.Approve(user.UserId, Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task ReturnToDraftAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetApprove);
        var budget = await LoadAsync(id, true, ct);
        budget.ReturnToDraft(await db.BudgetChanges.AnyAsync(c => c.BudgetId == id, ct));
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetDelete);
        await using var tx = await uow.BeginAsync(ct);
        var budget = await LoadAsync(id, true, ct);
        if (budget.Status != BudgetStatus.Draft) throw new DomainException("بودجه مصوب یا بایگانی‌شده حذف نمی‌شود؛ اول آن را به پیش‌نویس برگردانید.");
        db.Budgets.Remove(budget);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------

    private async Task<List<BudgetLineInput>> InputsAsync(List<BudgetLineRequest> lines, CancellationToken ct)
    {
        if (lines.Count > 3000) throw new DomainException("بودجه حداکثر ۳۰۰۰ ردیف دارد.");
        var accountIds = lines.Select(l => l.AccountId).OfType<int>().Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var detailIds = lines.SelectMany(l => new[] { l.CenterId, l.FactorId }).OfType<int>().Distinct().ToList();
        var details = await db.DetailAccounts.AsNoTracking().Where(d => detailIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        return lines.Select((l, i) =>
        {
            Account? account = null;
            if (l.AccountId is int a && !(accounts.TryGetValue(a, out account) && account.Level != AccountLevel.Group)) throw new DomainException($"ردیف {i + 1}: حساب باید کل یا معین باشد.");
            DetailAccount? Detail(int? id, Func<DetailAccount, bool> fits, string what) =>
                id is not int d ? null : details.TryGetValue(d, out var x) && fits(x) ? x : throw new DomainException($"ردیف {i + 1}: {what} پیدا نشد.");
            var center = Detail(l.CenterId, d => d.CostFunction is not null, "مرکز هزینه");
            var factor = Detail(l.FactorId, d => d.CostNature is not null, "عامل هزینه");
            // همان ناسازگاری‌هایی که سند رد می‌کند؛ چنین ردیفی هیچ‌وقت عملکرد نمی‌گیرد
            if (account?.CostFunction is { } function && center is not null && center.CostFunction != function) throw new DomainException($"ردیف {i + 1}: مرکز «{center.Title}» در معین «{account.Title}» ثبت نمی‌شود.");
            if (account?.CostNature is { } nature && factor is not null && factor.CostNature != nature) throw new DomainException($"ردیف {i + 1}: عامل «{factor.Title}» در حساب «{account.Title}» ثبت نمی‌شود.");
            return new BudgetLineInput(new BudgetKey(l.AccountId, l.FactorId, l.CenterId), l.Description, l.Months);
        }).ToList();
    }

    private async Task<Budget> LoadAsync(int id, bool tracking, CancellationToken ct)
    {
        var query = db.Budgets.Include(b => b.Lines);
        var budget = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException($"بودجه با شناسه {id} پیدا نشد.");
        access.DemandScope(ScopeKind.FiscalYear, budget.FiscalYearId);
        return budget;
    }

    private static BudgetLineDto Dto(int id, BudgetKey k, string? description, decimal[] months, decimal[] final, BudgetChart chart, BudgetNames names) =>
        new(id, k.AccountId, names.Account(k.AccountId), k.CenterId, names.Detail(k.CenterId), k.FactorId, names.Detail(k.FactorId), description, [.. months], [.. final], chart.SideOf(k.AccountId));

    private static List<string> Periods(FiscalYear year) => year.Periods.OrderBy(p => p.PeriodNo).Select(p => p.Title).ToList();
    internal static string? Stamp(DateTime? utc) => utc is { } t ? PersianDate.ToPersian(DateOnly.FromDateTime(PersianDate.ToIranTime(t))) : null;
}
