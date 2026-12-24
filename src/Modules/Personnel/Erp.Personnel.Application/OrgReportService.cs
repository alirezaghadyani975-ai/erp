using Erp.Personnel.Contracts;
using Erp.Personnel.Domain;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Personnel.Application;

/// <summary>گزارش‌های چارت سازمانی در یک تاریخ.</summary>
public class OrgReportService(IPersonnelDbContext db, IAccessControl access, TimeProvider clock)
{
    public static readonly IReadOnlyList<(string Key, string Title, string Help)> Types =
    [
        ("capacity", "ظرفیت و شاغل", "ظرفیت مصوب، تعداد شاغل و کمبود هر واحد و پست‌هایش. سرپرست موقت در شاغل حساب نمی‌شود."),
        ("vacant", "پست‌های خالی", "پست‌هایی که همه ظرفیتشان پر نیست، با سرپرست موقتشان."),
        ("unassigned", "کارکنان بی‌پست", "کارکنان شاغلی که در این تاریخ انتصاب اصلی ندارند؛ درخواست‌هایشان تأییدکننده‌ای ندارد."),
        ("history", "سوابق انتصاب", "همه انتصاب‌های هر کارمند از ابتدا، بدون توجه به تاریخ."),
        ("mismatch", "اختلاف با پرونده پرسنلی", "کارکنانی که شغل یا مرکز هزینه پرونده‌شان با پست یا واحدشان یکی نیست. انتصاب پرونده و حقوق را عوض نمی‌کند؛ اگر پرونده باید عوض شود، همان‌جا اصلاحش کنید."),
    ];

    public async Task<ReportTable> RunAsync(string type, string? date, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgView);
        var on = OrgLoader.ParseOptional(date) ?? clock.Today();
        var chart = await OrgLoader.LoadAsync(db, false, ct);
        var day = chart.At(on);
        var codes = chart.Positions.ToDictionary(p => p.Id, p => p.Code);
        List<string> at = [$"در تاریخ {PersianDate.ToPersian(on)}"];
        string Unit(int id) => day.Units[id].Title;
        string Name(int id) => chart.People.GetValueOrDefault(id)?.Name ?? "؟";
        int Filled(int position) => day.Holders(position).Count(a => a.Kind != AssignmentKind.Acting);
        string Acting(int position) => string.Join("، ", day.Holders(position).Where(a => a.Kind == AssignmentKind.Acting).Select(a => Name(a.EmployeeId)));

        switch (type)
        {
            case "vacant":
            {
                var lookups = await db.OrgLookups.ToDictionaryAsync(l => l.Id, l => l.Title, ct);
                return new ReportTable("پست‌های خالی", at,
                    [new("code", "کد پست", ReportColumnKind.Code), new("title", "پست"), new("unit", "واحد"), new("rank", "رده"), new("free", "ظرفیت خالی", ReportColumnKind.Number), new("acting", "سرپرست موقت")],
                    day.Positions.Where(p => Filled(p.Key) < p.Value.Headcount).OrderBy(p => Unit(p.Value.OrgUnitId), StringComparer.Ordinal).ThenBy(p => codes[p.Key]).Select(p => new ReportRow(new Dictionary<string, object?>
                    {
                        ["code"] = codes[p.Key], ["title"] = p.Value.Title, ["unit"] = Unit(p.Value.OrgUnitId), ["rank"] = p.Value.RankId is int r ? lookups.GetValueOrDefault(r) : null,
                        ["free"] = (decimal)(p.Value.Headcount - Filled(p.Key)), ["acting"] = Acting(p.Key),
                    })).ToList());
            }
            case "unassigned":
            {
                var main = day.Positions.Keys.SelectMany(day.Holders).Where(a => a.Kind == AssignmentKind.Main).Select(a => a.EmployeeId).ToHashSet();
                var rows = await FilesAsync(on, ct);
                return new ReportTable("کارکنان بی‌پست", at, [new("no", "شماره پرسنلی", ReportColumnKind.Code), new("name", "نام"), new("job", "شغل پرونده"), new("center", "مرکز هزینه"), new("hire", "تاریخ استخدام", ReportColumnKind.Code)],
                    rows.Where(e => !main.Contains(e.Id)).Select(e => new ReportRow(new Dictionary<string, object?>
                    {
                        ["no"] = e.No, ["name"] = Name(e.Id), ["job"] = e.Job, ["center"] = e.Center, ["hire"] = PersianDate.ToPersian(e.HireDate),
                    })).ToList());
            }
            case "history":
            {
                var positions = chart.Positions.ToDictionary(p => p.Id);
                var units = chart.Units.ToDictionary(u => u.Id);
                var rows = chart.Assignments.GroupBy(a => a.EmployeeId).OrderBy(g => Name(g.Key), StringComparer.Ordinal).Select(g => new ReportRow(
                    new Dictionary<string, object?> { ["title"] = Name(g.Key), ["count"] = (decimal)g.Count() },
                    g.OrderBy(a => a.StartDate).Select(a =>
                    {
                        var s = positions[a.PositionId].At(a.StartDate) ?? positions[a.PositionId].States.First();
                        return new ReportRow(new Dictionary<string, object?>
                        {
                            ["title"] = s.Title, ["unit"] = units[s.OrgUnitId].At(a.StartDate)?.Title, ["kind"] = OrgTitles.Of(a.Kind), ["from"] = PersianDate.ToPersian(a.StartDate),
                            ["to"] = OrgLoader.Date(chart.EndOf(a)), ["count"] = 1m, ["notes"] = a.Notes,
                        });
                    }).ToList())).ToList();
                return new ReportTable("سوابق انتصاب", [], [new("title", "کارمند / پست"), new("unit", "واحد"), new("kind", "نوع انتصاب"), new("from", "از تاریخ", ReportColumnKind.Code), new("to", "تا تاریخ", ReportColumnKind.Code),
                    new("count", "تعداد", ReportColumnKind.Number), new("notes", "توضیحات")], rows, true, "سوابق هر کارمند");
            }
            case "mismatch":
            {
                var jobs = await db.Jobs.ToDictionaryAsync(j => j.Id, j => j.Title, ct);
                var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
                return new ReportTable("اختلاف با پرونده پرسنلی", at,
                    [new("no", "شماره پرسنلی", ReportColumnKind.Code), new("name", "نام"), new("position", "پست"), new("job1", "شغل پست", Group: "شغل"), new("job2", "شغل پرونده", Group: "شغل"),
                     new("center1", "مرکز واحد", Group: "مرکز هزینه"), new("center2", "مرکز پرونده", Group: "مرکز هزینه")],
                    (await MismatchesAsync(day, on, ct)).Select(m => new ReportRow(new Dictionary<string, object?>
                    {
                        ["no"] = m.File.No, ["name"] = Name(m.File.Id), ["position"] = m.State.Title, ["job1"] = m.State.JobId is int j ? jobs.GetValueOrDefault(j) : null, ["job2"] = m.File.Job,
                        ["center1"] = m.CenterId is int c ? centers.GetValueOrDefault(c) : null, ["center2"] = m.File.Center,
                    })).ToList(), true);
            }
            default:
                return new ReportTable("ظرفیت و شاغل", at, [new("title", "واحد / پست"), new("count", "ظرفیت مصوب", ReportColumnKind.Number), new("filled", "شاغل", ReportColumnKind.Number), new("free", "خالی", ReportColumnKind.Number)],
                    ReportBuilder.TwoLevel(day.Positions, p => p.Value.OrgUnitId, Unit, p => p.Key, id => $"{day.Positions[id].Title} ({codes[id]})",
                    [
                        new Measure<KeyValuePair<int, PositionState>>("count", x => (decimal)x.Sum(p => p.Value.Headcount)),
                        new("filled", x => (decimal)x.Sum(p => Filled(p.Key))),
                        new("free", x => (decimal)x.Sum(p => p.Value.Headcount - Filled(p.Key))),
                    ]), ChildTitle: "به تفکیک پست");
        }
    }

    private sealed record File(int Id, string No, int? JobId, string? Job, int CenterId, string? Center, DateOnly HireDate);

    /// <summary>پرونده کارکنان شاغل در این تاریخ.</summary>
    private Task<List<File>> FilesAsync(DateOnly on, CancellationToken ct) =>
        db.Employees.Where(e => e.HireDate <= on && (e.LeaveDate == null || e.LeaveDate >= on)).OrderBy(e => e.PersonnelNo)
            .Select(e => new File(e.Id, e.PersonnelNo, e.JobId, db.Jobs.Where(j => j.Id == e.JobId).Select(j => j.Title).FirstOrDefault(), e.CostCenterId,
                db.Centers.Where(c => c.Id == e.CostCenterId).Select(c => c.Title).FirstOrDefault(), e.HireDate)).ToListAsync(ct);

    /// <summary>فقط چیزی که در چارت وارد شده مقایسه می‌شود: پست بی‌شغل یا واحد بی‌مرکز هزینه اختلاف نیست.</summary>
    private async Task<List<(File File, PositionState State, int? CenterId)>> MismatchesAsync(OrgDay day, DateOnly on, CancellationToken ct)
    {
        var files = (await FilesAsync(on, ct)).ToDictionary(f => f.Id);
        return day.Positions.Keys.SelectMany(day.Holders).Where(a => a.Kind == AssignmentKind.Main && files.ContainsKey(a.EmployeeId))
            .Select(a => (File: files[a.EmployeeId], State: day.Positions[a.PositionId], CenterId: day.Units[day.Positions[a.PositionId].OrgUnitId].CostCenterId))
            .Where(x => (x.State.JobId is int j && j != x.File.JobId) || (x.CenterId is int c && c != x.File.CenterId)).OrderBy(x => x.File.No).ToList();
    }

    internal async Task<int> MismatchCountAsync(CancellationToken ct)
    {
        var on = clock.Today();
        return (await MismatchesAsync((await OrgLoader.LoadAsync(db, false, ct)).At(on), on, ct)).Count;
    }
}

public static class OrgTitles
{
    public static string Of(AssignmentKind kind) => kind switch { AssignmentKind.Main => "اصلی", AssignmentKind.Secondary => "هم‌زمان", _ => "سرپرست موقت" };
}

/// <summary>یادآوری‌های چارت: انتصاب مدت‌دارِ رو به پایان و اختلاف پرونده پرسنلی با پست.</summary>
public class OrgReminders(IPersonnelDbContext db, OrgReportService reports, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Ending = "hr.assignment.ending", Mismatch = "hr.org.mismatch";

    public IEnumerable<ReminderKind> Kinds => access.Has(PersonnelPermissions.OrgView) ? [new(Ending, "پایان انتصاب‌ها"), new(Mismatch, "اختلاف چارت با پرونده پرسنلی")] : [];

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        if (!access.Has(PersonnelPermissions.OrgView) || !await db.Assignments.AnyAsync(ct)) return [];
        var (today, list) = (clock.Today(), new List<Reminder>());
        var until = today.AddDays(30);
        var ending = await (from a in db.Assignments join e in db.Employees on a.EmployeeId equals e.Id join p in db.Persons on e.PersonId equals p.Id
                            where a.EndDate >= today && a.EndDate <= until && e.LeaveDate == null
                                  // انتقالی که ادامه‌اش ثبت شده یادآوری نمی‌خواهد
                                  && !db.Assignments.Any(n => n.EmployeeId == a.EmployeeId && n.Id != a.Id && n.StartDate > a.EndDate)
                            orderby a.EndDate select new { p.DisplayName, a.EndDate }).ToListAsync(ct);
        list.AddRange(ending.Select(x => new Reminder(Ending, $"انتصاب «{x.DisplayName}» در {PersianDate.ToPersian(x.EndDate!.Value)} تمام می‌شود.", "/hr/assignments")));
        if (await reports.MismatchCountAsync(ct) is > 0 and var n) list.Add(new Reminder(Mismatch, $"شغل یا مرکز هزینه پرونده {n} کارمند با پستش یکی نیست.", "/hr/org/reports?type=mismatch"));
        return list;
    }
}
