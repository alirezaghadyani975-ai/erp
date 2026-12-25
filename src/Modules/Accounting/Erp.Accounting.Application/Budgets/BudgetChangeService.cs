using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.Budgets;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Budgets;

public sealed record SaveBudgetChangeRequest(int BudgetId, string Date, BudgetChangeKind Kind, string? Description, List<BudgetChangeLineInput> Lines);

/// <param name="Amount">متمم: جمع تغییر؛ جابه‌جایی: جمع مبلغ جابه‌جاشده.</param>
public sealed record BudgetChangeListItemDto(int Id, int DocNo, string Date, int BudgetId, string Budget, BudgetChangeKind Kind, BudgetChangeStatus Status, decimal Amount, string? Description);

public sealed record BudgetChangeLineDto(int BudgetLineId, string Line, byte PeriodNo, string Period, decimal Amount);

public sealed record BudgetChangeDto(int Id, int DocNo, string Date, int BudgetId, string Budget, BudgetChangeKind Kind, BudgetChangeStatus Status, string? ApprovedAt, string? Description, List<BudgetChangeLineDto> Lines);

/// <summary>متمم و جابه‌جایی بودجه مصوب.</summary>
public class BudgetChangeService(IAccountingDbContext db, IUnitOfWork uow, ICurrentUser user, TimeProvider clock, IAccessControl access, IProcessGate gate)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<List<BudgetChangeListItemDto>> ListAsync(int? budgetId, string? term, CancellationToken ct, int? latest = null)
    {
        access.Demand(AccountingPermissions.BudgetView);
        var budgets = await db.Budgets.AsNoTracking().Select(b => new { b.Id, b.Title, b.FiscalYearId }).ToDictionaryAsync(b => b.Id, ct);
        var rows = await db.BudgetChanges.AsNoTracking().Include(c => c.Lines).Where(c => budgetId == null || c.BudgetId == budgetId).OrderByDescending(c => c.DocNo).ToListAsync(ct);
        term = PersianText.NormalizeOrNull(term);
        return rows.Where(c => access.CanUse(ScopeKind.FiscalYear, budgets[c.BudgetId].FiscalYearId))
            .Where(c => term is null || (c.Description ?? "").Contains(term) || budgets[c.BudgetId].Title.Contains(term) || c.DocNo.ToString() == term).Take(latest ?? int.MaxValue)
            .Select(c => new BudgetChangeListItemDto(c.Id, c.DocNo, PersianDate.ToPersian(c.DocDate), c.BudgetId, budgets[c.BudgetId].Title, c.Kind, c.Status,
                c.Kind == BudgetChangeKind.Transfer ? c.Lines.Where(l => l.Amount > 0).Sum(l => l.Amount) : c.Lines.Sum(l => l.Amount), c.Description)).ToList();
    }

    public async Task<BudgetChangeDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetView);
        var c = await LoadAsync(id, false, ct);
        var budget = await db.Budgets.AsNoTracking().Include(b => b.Lines).FirstAsync(b => b.Id == c.BudgetId, ct);
        var lines = budget.Lines.ToDictionary(l => l.Id);
        var names = await BudgetNames.LoadAsync(db, await BudgetChart.LoadAsync(db, ct), budget.Lines.SelectMany(l => new[] { l.FactorId, l.CenterId }), ct);
        var periods = await db.FiscalYears.AsNoTracking().Where(y => y.Id == budget.FiscalYearId).SelectMany(y => y.Periods).ToDictionaryAsync(p => p.PeriodNo, p => p.Title, ct);
        return new BudgetChangeDto(c.Id, c.DocNo, PersianDate.ToPersian(c.DocDate), c.BudgetId, budget.Title, c.Kind, c.Status, BudgetService.Stamp(c.ApprovedAt), c.Description,
            c.Lines.OrderBy(l => l.RowNo).Select(l => new BudgetChangeLineDto(l.BudgetLineId, names.Of(lines[l.BudgetLineId].Key), l.PeriodNo, periods.GetValueOrDefault(l.PeriodNo, "؟"), l.Amount)).ToList());
    }

    public async Task<int> CreateAsync(SaveBudgetChangeRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetCreate);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("no:BudgetChange", ct);
        var budget = await BudgetAsync(r.BudgetId, ct);
        var change = new BudgetChange(budget.Id, (await db.BudgetChanges.MaxAsync(c => (int?)c.DocNo, ct) ?? 0) + 1, user.UserId, Now);
        Apply(change, budget, r);
        db.BudgetChanges.Add(change);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return change.Id;
    }

    public async Task UpdateAsync(int id, SaveBudgetChangeRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetEdit);
        await using var tx = await uow.BeginAsync(ct);
        var change = await LoadAsync(id, true, ct);
        Apply(change, await BudgetAsync(change.BudgetId, ct), r);
        change.Touch(Now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetDelete);
        await using var tx = await uow.BeginAsync(ct);
        var change = await LoadAsync(id, true, ct);
        if (change.Status != BudgetChangeStatus.Draft) throw new DomainException("اصلاحیه تأییدشده حذف نمی‌شود؛ اول تأییدش را برگردانید.");
        db.BudgetChanges.Remove(change);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public Task ApproveAsync(int id, CancellationToken ct) => SwitchAsync(id, approve: true, ct);

    /// <summary>برگشت تأیید؛ اگر رقمی که داده بود جای دیگری جابه‌جا شده باشد رد می‌شود.</summary>
    public Task ReturnToDraftAsync(int id, CancellationToken ct) => SwitchAsync(id, approve: false, ct);

    private async Task SwitchAsync(int id, bool approve, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.BudgetApprove);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("budget:approve", ct); // دو اصلاحیه هم‌زمان ردیفی را منفی نکنند
        var change = await LoadAsync(id, true, ct);
        var budget = await BudgetAsync(change.BudgetId, ct);
        if (approve)
        {
            await gate.DemandApprovedAsync("BudgetChange", id, ct);
            change.Approve(user.UserId, Now);
        }
        else change.ReturnToDraft();
        await db.SaveChangesAsync(ct);

        var book = await BudgetBook.LoadAsync(db, budget, ct);
        foreach (var line in book.Lines)
        {
            var month = Array.FindIndex(line.Final, m => m < 0);
            if (month < 0) continue;
            var names = await BudgetNames.LoadAsync(db, book.Chart, [line.Key.FactorId, line.Key.CenterId], ct);
            var period = await db.FiscalYears.AsNoTracking().Where(y => y.Id == budget.FiscalYearId).SelectMany(y => y.Periods).Where(p => p.PeriodNo == month + 1).Select(p => p.Title).FirstOrDefaultAsync(ct);
            throw new DomainException($"بودجه «{names.Of(line.Key)}» در {period} با این کار {line.Final[month]:#,0} می‌شود؛ رقم هیچ ماهی منفی نمی‌شود.");
        }
        await tx.CommitAsync(ct);
    }

    private static void Apply(BudgetChange change, Budget budget, SaveBudgetChangeRequest r)
    {
        var ids = budget.Lines.Select(l => l.Id).ToHashSet();
        if (r.Lines.Any(l => !ids.Contains(l.BudgetLineId))) throw new DomainException("ردیف بودجه انتخاب نشده یا در این بودجه نیست.");
        change.Set(PersianDate.Parse(r.Date), r.Kind, r.Description, r.Lines);
    }

    private async Task<Budget> BudgetAsync(int id, CancellationToken ct)
    {
        var budget = await db.Budgets.AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new DomainException("بودجه انتخاب نشده یا پیدا نشد.");
        access.DemandScope(ScopeKind.FiscalYear, budget.FiscalYearId);
        return budget.Status == BudgetStatus.Approved ? budget : throw new DomainException("متمم و جابه‌جایی فقط برای بودجه مصوب است؛ بودجه پیش‌نویس را مستقیم اصلاح کنید.");
    }

    private async Task<BudgetChange> LoadAsync(int id, bool tracking, CancellationToken ct)
    {
        var query = db.BudgetChanges.Include(c => c.Lines);
        var change = await (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException($"اصلاحیه بودجه با شناسه {id} پیدا نشد.");
        access.DemandScope(ScopeKind.FiscalYear, await db.Budgets.Where(b => b.Id == change.BudgetId).Select(b => b.FiscalYearId).FirstAsync(ct));
        return change;
    }
}
