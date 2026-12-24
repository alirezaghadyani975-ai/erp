using Erp.Personnel.Contracts;
using Erp.Personnel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Personnel.Application;

/// <summary>چارت برای فرایندساز؛ چارت یک بار در هر عملیات خوانده می‌شود. مجوز نمی‌خواهد (کار داخلی موتور فرایند).</summary>
public class OrgDirectory(IPersonnelDbContext db) : IOrgDirectory
{
    private OrgChart? _chart;
    private Dictionary<int, int?> _users = [];
    private Dictionary<int, int> _ranks = [];

    private async Task<OrgDay> DayAsync(DateOnly date, CancellationToken ct)
    {
        if (_chart is null)
        {
            _users = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.UserId, ct);
            _ranks = (await db.OrgLookups.ToListAsync(ct)).Where(l => l.Category == "org_rank").OrderBy(l => l.SortOrder).ThenBy(l => l.Id).Select((l, i) => (l.Id, i)).ToDictionary(x => x.Id, x => x.i);
            _chart = await OrgLoader.LoadAsync(db, false, ct);
        }
        return _chart.At(date);
    }

    private OrgPostRef Post(OrgDay day, ApprovalStep step)
    {
        var state = day.Positions[step.PositionId];
        return new OrgPostRef(step.PositionId, state.Title, state.RankId, state.RankId is int r && _ranks.TryGetValue(r, out var order) ? order : null,
            step.Approvers.Select(a => Member(a.EmployeeId, (byte)a.Role)).ToList());
    }

    private OrgMemberRef Member(int employeeId, byte kind) => new(employeeId, _users.GetValueOrDefault(employeeId), _chart!.People.GetValueOrDefault(employeeId)?.Name ?? "؟", kind);

    public async Task<List<OrgPostRef>> ManagersAsync(int employeeId, DateOnly date, CancellationToken ct)
    {
        var day = await DayAsync(date, ct);
        // پست اصلی کارمند؛ اگر ندارد هر پستی که امروز دارد
        var position = _chart!.Assignments.Where(a => a.EmployeeId == employeeId && _chart.Covers(a, date) && day.Positions.ContainsKey(a.PositionId)).OrderBy(a => a.Kind).Select(a => (int?)a.PositionId).FirstOrDefault();
        return position is not int id ? [] : day.ApprovalPath(id, employeeId).Where(s => s.Approvers.Count > 0).Select(s => Post(day, s)).ToList();
    }

    public async Task<OrgPostRef?> PositionAsync(int positionId, int? requesterId, DateOnly date, CancellationToken ct)
    {
        var day = await DayAsync(date, ct);
        return day.Positions.ContainsKey(positionId) && day.StepOf(positionId, requesterId) is { Approvers.Count: > 0 } step ? Post(day, step) : null;
    }

    public async Task<OrgPostRef?> UnitHeadAsync(int unitId, int? requesterId, DateOnly date, CancellationToken ct)
    {
        var day = await DayAsync(date, ct);
        for (int? unit = unitId, guard = 0; unit is int u && guard < 100; unit = day.Units.GetValueOrDefault(u)?.ParentUnitId, guard++)
            if (day.HeadOf(u) is int head && day.StepOf(head, requesterId) is { Approvers.Count: > 0 } step) return Post(day, step);
        return null;
    }

    public async Task<int?> RankOrderAsync(int rankId, CancellationToken ct)
    {
        await DayAsync(DateOnly.MaxValue.AddYears(-1), ct);
        return _ranks.TryGetValue(rankId, out var order) ? order : null;
    }

    public async Task<List<OrgMemberRef>> PresentAsync(IReadOnlyCollection<int> employeeIds, DateOnly date, CancellationToken ct)
    {
        var day = await DayAsync(date, ct);
        return employeeIds.Select(e => day.IsPresent(e) ? Member(e, 1) : day.PresentSubstitute(e) is int s ? Member(s, 3) : null).OfType<OrgMemberRef>().DistinctBy(m => m.EmployeeId).ToList();
    }

    public async Task<(int Id, string Name)?> EmployeeOfAsync(int userId, CancellationToken ct) =>
        await (from e in db.Employees join p in db.Persons on e.PersonId equals p.Id where e.UserId == userId && e.Status != EmployeeStatus.Left select new { e.Id, p.DisplayName }).FirstOrDefaultAsync(ct) is { } x
            ? (x.Id, x.DisplayName) : null;

    public async Task<List<int>> StandsInForAsync(int employeeId, DateOnly date, CancellationToken ct)
    {
        if (!await db.Substitutes.AnyAsync(s => s.StartDate <= date && (s.EndDate == null || s.EndDate >= date), ct)) return [];
        var day = await DayAsync(date, ct);
        return _chart!.People.Keys.Where(p => p != employeeId && !day.IsPresent(p) && day.PresentSubstitute(p) == employeeId).ToList();
    }
}
