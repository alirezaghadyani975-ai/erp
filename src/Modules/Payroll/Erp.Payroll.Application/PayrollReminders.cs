using System.Globalization;
using Erp.Payroll.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Payroll.Application;

/// <summary>حقوق ماه‌های گذشته که هنوز قطعی نشده است.</summary>
public class PayrollReminders(IPayrollDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Runs = "pay.runs";

    public IEnumerable<ReminderKind> Kinds
    {
        get { if (access.Has(PayrollPermissions.RunView)) yield return new(Runs, "حقوق قطعی‌نشده ماه‌های قبل"); }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        if (!access.Has(PayrollPermissions.RunView)) return [];
        var calendar = new PersianCalendar();
        var now = clock.GetLocalNow().DateTime;
        var current = calendar.GetYear(now) * 12 + calendar.GetMonth(now);
        var open = await db.Runs.AsNoTracking().Where(r => r.Status != PayRunStatus.Final && r.Year * 12 + r.Month < current)
            .OrderBy(r => r.Year).ThenBy(r => r.Month).Select(r => new { r.Id, r.Year, r.Month }).ToListAsync(ct);
        if (open.Count == 0) return [];
        var months = string.Join("، ", open.Select(r => $"{r.Year}/{r.Month:00}").Distinct());
        return [new Reminder(Runs, $"حقوق {months} هنوز قطعی نشده و سند ندارد.", open.Count == 1 ? $"/payroll/runs/{open[0].Id}" : "/payroll/runs", true)];
    }
}
