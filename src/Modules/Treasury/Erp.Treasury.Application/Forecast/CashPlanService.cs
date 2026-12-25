using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

/// <param name="FirstDate">شمسی.</param>
public sealed record SaveCashPlanRequest(string Title, CashDirection Direction, decimal Amount, string FirstDate, CashPlanRepeat Repeat, int? Occurrences, int? PersonId, int? BankAccountId, bool IsActive, string? Description);

/// <param name="Next">نوبت بعدی؛ خالی = تمام شده.</param>
/// <param name="DoneThrough">نوبت‌های تا این تاریخ دستی «انجام شد» خورده‌اند.</param>
public sealed record CashPlanDto(int Id, string Title, CashDirection Direction, decimal Amount, string FirstDate, CashPlanRepeat Repeat, int? Occurrences, string? LastDate, string? Next, string? DoneThrough,
    int? PersonId, string? Person, int? BankAccountId, string? BankAccount, bool IsActive, string? Description);

/// <summary>دریافت و پرداخت‌های ثابت که در پیش‌بینی نقدینگی می‌آیند و سندی ندارند.</summary>
public class CashPlanService(ITreasuryDbContext db, CashForecastSource source, IAccessControl access)
{
    public async Task<List<CashPlanDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastView);
        var plans = (await db.CashPlans.AsNoTracking().ToListAsync(ct)).Where(CanSee).ToList();
        var people = plans.Select(p => p.PersonId).OfType<int>().Distinct().ToList();
        var names = await db.Persons.Where(p => people.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var banks = await db.BankAccounts.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Title, ct);
        var today = source.Today;
        return plans.Select(p => (Plan: p, Next: p.NextFrom(today))).OrderByDescending(x => x.Plan.IsActive).ThenBy(x => x.Next ?? DateOnly.MaxValue).ThenBy(x => x.Plan.Title, StringComparer.Ordinal)
            .Select(x => new CashPlanDto(x.Plan.Id, x.Plan.Title, x.Plan.Direction, x.Plan.Amount, PersianDate.ToPersian(x.Plan.FirstDate), x.Plan.Repeat, x.Plan.Occurrences, Text(x.Plan.LastDate), Text(x.Next),
                x.Plan.DoneThrough >= today ? Text(x.Plan.DoneThrough) : null, x.Plan.PersonId, x.Plan.PersonId is int person ? names.GetValueOrDefault(person) : null,
                x.Plan.BankAccountId, x.Plan.BankAccountId is int bank ? banks.GetValueOrDefault(bank) : null, x.Plan.IsActive, x.Plan.Description)).ToList();
    }

    public async Task<int> SaveAsync(int? id, SaveCashPlanRequest r, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        if (!PersianDate.TryParse(r.FirstDate, out var first)) throw new DomainException(r.Repeat == CashPlanRepeat.Once ? "تاریخ معتبر نیست." : "تاریخ اولین نوبت معتبر نیست.");
        if (r.BankAccountId is int bank)
        {
            access.DemandScope(ScopeKind.BankAccount, bank);
            if (await db.BankAccounts.Where(b => b.Id == bank).Select(b => (short?)b.CurrencyId).FirstOrDefaultAsync(ct) is not null) throw new DomainException("مبلغ دریافت و پرداخت ثابت به ریال است؛ حساب ریالی انتخاب کنید یا خالی بگذارید.");
        }
        CashPlan plan;
        if (id is int existing) plan = await LoadAsync(existing, ct);
        else db.Add(plan = new CashPlan(r.Title));
        plan.Update(r.Title, r.Direction, r.Amount, first, r.Repeat, r.Occurrences, r.PersonId, r.BankAccountId, r.IsActive, r.Description);
        await db.SaveChangesAsync(ct);
        return plan.Id;
    }

    /// <summary>نوبت بعدی زودتر انجام شده (سندش در فرم پرداخت یا دریافت ثبت شده) و دیگر در پیش‌بینی نیاید.</summary>
    /// <returns>تاریخ نوبتی که انجام‌شده خورد.</returns>
    public async Task<string> MarkDoneAsync(int id, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        var plan = await LoadAsync(id, ct);
        var next = plan.NextFrom(source.Today) ?? throw new DomainException("نوبتی نمانده است.");
        plan.MarkDone(next);
        await db.SaveChangesAsync(ct);
        return PersianDate.ToPersian(next);
    }

    public async Task ClearDoneAsync(int id, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        (await LoadAsync(id, ct)).ClearDone();
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        db.Remove(await LoadAsync(id, ct));
        await db.SaveChangesAsync(ct);
    }

    private bool CanSee(CashPlan p) => p.BankAccountId is not int bank || access.CanUse(ScopeKind.BankAccount, bank);

    private async Task<CashPlan> LoadAsync(int id, CancellationToken ct)
    {
        var plan = await db.CashPlans.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("این دریافت یا پرداخت ثابت پیدا نشد.");
        if (plan.BankAccountId is int bank) access.DemandScope(ScopeKind.BankAccount, bank);
        return plan;
    }

    private static string? Text(DateOnly? date) => date is { } d ? PersianDate.ToPersian(d) : null;
}
