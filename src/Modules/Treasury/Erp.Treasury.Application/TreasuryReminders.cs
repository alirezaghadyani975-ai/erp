using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

/// <summary>سررسید چک‌ها (تا ۷ روز آینده و گذشته) و اعتبار ضمانت‌نامه‌ها و سندهای تضمینی (تا ۳۰ روز آینده).</summary>
public class TreasuryReminders(ITreasuryDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    public const int ChequeDays = 7, GuaranteeDays = 30;
    private const string ChequesIn = "trs.cheques-in", ChequesOut = "trs.cheques-out", Guarantees = "trs.guarantees", Overdue = "trs.overdue";

    private bool CanSeeGuarantees => access.Has(TreasuryPermissions.GuaranteeView) || access.Has(TreasuryPermissions.InstrumentView);

    public IEnumerable<ReminderKind> Kinds
    {
        get
        {
            if (access.Has(TreasuryPermissions.Reports))
            {
                yield return new(ChequesIn, "سررسید چک‌های دریافتنی");
                yield return new(ChequesOut, "سررسید چک‌های پرداختنی");
            }
            if (access.Has(TreasuryPermissions.SettleView)) yield return new(Overdue, "فاکتورهای فروش سررسیدگذشته");
            if (CanSeeGuarantees) yield return new(Guarantees, "اعتبار ضمانت‌نامه‌ها و سندهای تضمینی");
        }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var result = new List<Reminder>();
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        if (access.Has(TreasuryPermissions.Reports)) await ChequesAsync(result, today, ct);
        if (access.Has(TreasuryPermissions.SettleView)) await OverdueAsync(result, today, ct);
        if (CanSeeGuarantees) await GuaranteesAsync(result, today, ct);
        return result;
    }

    private async Task ChequesAsync(List<Reminder> result, DateOnly today, CancellationToken ct)
    {
        var until = today.AddDays(ChequeDays);
        var received = db.ReceivedCheques.AsNoTracking()
            .Where(c => c.DueDate <= until && (c.Status == ReceivedChequeStatus.InBox || c.Status == ReceivedChequeStatus.InCollection));
        if (access.Ids(ScopeKind.CashBox) is { } boxes) received = received.Where(c => c.CashBoxId == null || boxes.Contains(c.CashBoxId.Value));
        if (access.Ids(ScopeKind.BankAccount) is { } banks) received = received.Where(c => c.BankAccountId == null || banks.Contains(c.BankAccountId.Value));
        var inRows = await received.Select(c => new { c.DueDate, c.Amount, InBox = c.Status == ReceivedChequeStatus.InBox }).ToListAsync(ct);

        void Add(string kind, string url, bool overdue, IEnumerable<decimal> amounts, string text)
        {
            var list = amounts.ToList();
            if (list.Count > 0) result.Add(new Reminder(kind, $"{list.Count} {text} (جمع {list.Sum():#,0} ریال).", url, overdue));
        }
        const string inUrl = "/treasury/reports/cheques-in", outUrl = "/treasury/reports/cheques-out";
        Add(ChequesIn, inUrl, true, inRows.Where(c => c.InBox && c.DueDate < today).Select(c => c.Amount), "چک دریافتنی سررسیدش گذشته و هنوز در صندوق است");
        Add(ChequesIn, inUrl, true, inRows.Where(c => !c.InBox && c.DueDate < today).Select(c => c.Amount), "چک واگذارشده به بانک سررسیدش گذشته و نتیجه‌اش (وصول یا برگشت) ثبت نشده است");
        Add(ChequesIn, inUrl, false, inRows.Where(c => c.DueDate >= today).Select(c => c.Amount), $"چک دریافتنی تا {ChequeDays} روز آینده سررسید می‌شود");

        var issued = db.IssuedCheques.AsNoTracking().Where(c => c.DueDate <= until && c.Status == IssuedChequeStatus.Issued);
        if (access.Ids(ScopeKind.BankAccount) is { } ids) issued = issued.Where(c => ids.Contains(c.BankAccountId));
        var outRows = await issued.Select(c => new { c.DueDate, c.Amount }).ToListAsync(ct);
        Add(ChequesOut, outUrl, true, outRows.Where(c => c.DueDate < today).Select(c => c.Amount), "چک پرداختنی سررسیدش گذشته و پاس شدنش ثبت نشده است");
        Add(ChequesOut, outUrl, false, outRows.Where(c => c.DueDate >= today).Select(c => c.Amount), $"چک پرداختنی تا {ChequeDays} روز آینده سررسید می‌شود؛ موجودی بانک را کنترل کنید");
    }

    /// <summary>فقط فاکتوری که سررسید دارد؛ فاکتور بی‌سررسید در صفحه تسویه دیده می‌شود.</summary>
    private async Task OverdueAsync(List<Reminder> result, DateOnly today, CancellationToken ct)
    {
        var left = await db.Invoices.Where(i => i.Kind == 1 && i.DueDate < today && i.Total - i.Returned > i.Settled).Select(i => i.Total - i.Returned - i.Settled).ToListAsync(ct);
        if (left.Count > 0) result.Add(new Reminder(Overdue, $"{left.Count} فاکتور فروش سررسیدش گذشته و تسویه نشده است (جمع {left.Sum():#,0} ریال).", "/treasury/settlements", true));
    }

    private async Task GuaranteesAsync(List<Reminder> result, DateOnly today, CancellationToken ct)
    {
        var until = today.AddDays(GuaranteeDays);

        void Add(string url, List<DateOnly> dates, string what)
        {
            var (past, soon) = (dates.Count(d => d < today), dates.Count(d => d >= today));
            if (past > 0) result.Add(new Reminder(Guarantees, $"اعتبار {past} {what} تمام شده است.", url, true));
            if (soon > 0) result.Add(new Reminder(Guarantees, $"اعتبار {soon} {what} تا {GuaranteeDays} روز آینده تمام می‌شود.", url));
        }

        if (access.Has(TreasuryPermissions.InstrumentView))
        {
            var own = db.BankGuarantees.AsNoTracking().Where(g => g.Status != BankGuaranteeStatus.Cancelled && g.ExpiryDate != null && g.ExpiryDate <= until);
            if (access.Ids(ScopeKind.BankAccount) is { } banks) own = own.Where(g => banks.Contains(g.BankAccountId));
            Add("/treasury/instruments", await own.Select(g => g.ExpiryDate!.Value).ToListAsync(ct), "ضمانت‌نامه بانکی");
        }
        if (access.Has(TreasuryPermissions.GuaranteeView))
        {
            // ضمانت‌نامه‌ای که از تعریف‌های خودمان تحویل شده بالاتر شمرده شده است
            var docs = db.Guarantees.AsNoTracking().Own(access)
                .Where(g => !g.IsReturned && g.BankGuaranteeId == null && g.DueDate != null && g.DueDate <= until);
            Add("/treasury/guarantees", await docs.Select(g => g.DueDate!.Value).ToListAsync(ct), "سند تضمینی مستردنشده");
        }
    }
}
