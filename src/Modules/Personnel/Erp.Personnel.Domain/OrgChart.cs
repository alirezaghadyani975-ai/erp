using Erp.Personnel.Contracts;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;

namespace Erp.Personnel.Domain;

/// <summary>کارمند از دید چارت: تا روز ترک کار در پستش است؛ تعلیق یعنی فعلاً نیست.</summary>
public sealed record OrgPerson(int Id, string Name, DateOnly? LeaveDate, bool IsSuspended);

/// <summary>چرا این نفر تأییدکننده یک پست است.</summary>
public enum ApproverRole : byte { Holder = 1, Acting = 2, Substitute = 3 }

/// <param name="InsteadOf">در جانشینی: کارمندی که نیست.</param>
public sealed record Approver(int EmployeeId, ApproverRole Role, int? InsteadOf = null);

/// <summary>یک پله از مسیر تأیید. اگر تأییدکننده ندارد، <see cref="SkipReason"/> می‌گوید چرا از این پست رد می‌شویم.</summary>
public sealed record ApprovalStep(int PositionId, IReadOnlyList<Approver> Approvers, string? SkipReason);

/// <summary>
/// کل چارت در همه تاریخ‌ها: واحدها، پست‌ها، انتصاب‌ها و جانشین‌ها. قاعده‌هایی که به بیش از یک رکورد مربوط‌اند (حلقه، رئیس دوم، ظرفیت، ...)
/// اینجا کنترل می‌شوند؛ چارت یک روز با <see cref="At"/>.
/// </summary>
public sealed class OrgChart(IEnumerable<OrgUnit> units, IEnumerable<Position> positions, IEnumerable<Assignment> assignments,
    IEnumerable<Substitute> substitutes, IEnumerable<OrgPerson> people)
{
    public List<OrgUnit> Units { get; } = units.ToList();
    public List<Position> Positions { get; } = positions.ToList();
    public List<Assignment> Assignments { get; } = assignments.ToList();
    public List<Substitute> Substitutes { get; } = substitutes.ToList();
    public IReadOnlyDictionary<int, OrgPerson> People { get; } = people.ToDictionary(p => p.Id);

    public OrgDay At(DateOnly date) => new(this, date);

    /// <summary>آخرین روز واقعی انتصاب: پایان ثبت‌شده یا ترک کار، هر کدام زودتر.</summary>
    public DateOnly? EndOf(Assignment a)
    {
        var left = People.GetValueOrDefault(a.EmployeeId)?.LeaveDate;
        return left is null ? a.EndDate : a.EndDate is { } end && end < left ? end : left;
    }

    /// <summary>ساختار در همه تاریخ‌هایی که چیزی عوض می‌شود درست است؟ (هر چه بین دو تغییر است مثل روز اولش است.)</summary>
    public void EnsureStructure()
    {
        var dates = Units.SelectMany(u => u.States.Select(s => s.FromDate)).Concat(Positions.SelectMany(p => p.States.Select(s => s.FromDate)))
            .Concat(Units.Select(u => u.EndDate).Concat(Positions.Select(p => p.EndDate)).Where(d => d is not null).Select(d => d!.Value.AddDays(1)))
            .Distinct().Order();
        foreach (var date in dates) At(date).EnsureValid();
    }

    /// <summary>انتصاب‌ها در عمر پست و ظرفیت آن می‌گنجند و هر کارمند در هر روز یک انتصاب اصلی دارد.</summary>
    public void EnsureAssignments()
    {
        foreach (var byEmployee in Assignments.Where(a => a.Kind == AssignmentKind.Main).GroupBy(a => a.EmployeeId))
        {
            Assignment? previous = null;
            foreach (var a in byEmployee.OrderBy(a => a.StartDate))
            {
                if (previous is not null && Timeline.Overlaps(previous.StartDate, previous.EndDate, a.StartDate, a.EndDate))
                    throw new DomainException($"«{Name(a.EmployeeId)}» در تاریخ {PersianDate.ToPersian(a.StartDate)} دو انتصاب اصلی دارد: «{TitleOf(previous)}» و «{TitleOf(a)}». " +
                                              "پست دوم را «هم‌زمان» ثبت کنید یا انتصاب قبلی را ببندید.");
                previous = a;
            }
        }

        var byPosition = Assignments.ToLookup(a => a.PositionId);
        foreach (var p in Positions)
        {
            var list = byPosition[p.Id].ToList();
            if (list.Count == 0) continue;
            foreach (var a in list)
            {
                if (a.StartDate < p.StartDate)
                    throw new DomainException($"پست {p.Code} از {PersianDate.ToPersian(p.StartDate)} ایجاد شده و انتصاب «{Name(a.EmployeeId)}» پیش از آن است.");
                if (p.EndDate is { } end && (EndOf(a) is not { } last || last > end))
                    throw new DomainException($"پست {p.Code} تا {PersianDate.ToPersian(end)} است ولی «{Name(a.EmployeeId)}» بعد از آن هم در این پست است؛ اول انتصابش را ببندید.");
            }
            foreach (var date in list.Select(a => a.StartDate).Concat(p.States.Select(s => s.FromDate)).Distinct())
            {
                if (p.At(date) is not { } state) continue;
                var filled = list.Where(a => a.Kind != AssignmentKind.Acting && Covers(a, date)).ToList();
                if (filled.Count > state.Headcount)
                    throw new DomainException($"ظرفیت پست {p.Code} «{state.Title}» {state.Headcount} نفر است و در {PersianDate.ToPersian(date)} {filled.Count} نفر در آن هستند" +
                                              (state.Headcount == 1 ? $" ({string.Join("، ", filled.Select(a => Name(a.EmployeeId)))})." : "."));
            }
        }
    }

    public bool Covers(Assignment a, DateOnly date) => a.StartDate <= date && !(EndOf(a) < date);

    internal string Name(int employeeId) => People.GetValueOrDefault(employeeId)?.Name ?? "؟";

    private string TitleOf(Assignment a) => Positions.FirstOrDefault(p => p.Id == a.PositionId)?.At(a.StartDate)?.Title ?? "؟";
}

/// <summary>چارت در یک روز.</summary>
public sealed class OrgDay
{
    private readonly OrgChart _chart;
    private readonly ILookup<int, Assignment> _holders;
    private readonly Dictionary<int, int> _heads = [];
    private readonly Dictionary<int, int> _away;

    internal OrgDay(OrgChart chart, DateOnly date)
    {
        (_chart, Date) = (chart, date);
        Units = chart.Units.Select(u => (u.Id, State: u.At(date))).Where(x => x.State is not null).ToDictionary(x => x.Id, x => x.State!);
        Positions = chart.Positions.Select(p => (p.Id, State: p.At(date))).Where(x => x.State is not null).ToDictionary(x => x.Id, x => x.State!);
        foreach (var (id, s) in Positions.Where(p => p.Value.IsHead)) _heads.TryAdd(s.OrgUnitId, id);
        _holders = chart.Assignments.Where(a => chart.Covers(a, date) && Positions.ContainsKey(a.PositionId)).ToLookup(a => a.PositionId);
        _away = chart.Substitutes.Where(s => s.StartDate <= date && !(s.EndDate < date)).GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.First().SubstituteId);
    }

    public DateOnly Date { get; }
    public IReadOnlyDictionary<int, OrgUnitState> Units { get; }
    public IReadOnlyDictionary<int, PositionState> Positions { get; }

    public IEnumerable<Assignment> Holders(int positionId) => _holders[positionId];

    public int? HeadOf(int unitId) => _heads.TryGetValue(unitId, out var id) ? id : null;

    /// <summary>جانشین کارمند در این روز؛ خودش یعنی جانشین ندارد.</summary>
    public int? SubstituteOf(int employeeId) => _away.TryGetValue(employeeId, out var id) ? id : null;

    /// <summary>پست بالاتر: اگر روی خود پست آمده همان؛ وگرنه رئیس همان واحد، و برای رئیس واحد (یا واحد بی‌رئیس) رئیس نزدیک‌ترین واحد بالاتر.</summary>
    public int? ManagerOf(int positionId)
    {
        var state = Positions[positionId];
        if (state.ParentPositionId is int explicitParent) return explicitParent;
        var unit = state.OrgUnitId;
        if (HeadOf(unit) is int head && head != positionId) return head;
        for (var guard = 0; Units.GetValueOrDefault(unit)?.ParentUnitId is int parent && guard < 100; guard++)
        {
            if (HeadOf(parent) is int h && h != positionId) return h;
            unit = parent;
        }
        return null;
    }

    /// <summary>
    /// مسیر تأیید درخواست کارمند از پست او تا بالاترین پست. در هر پله: شاغل حاضر، بعد سرپرست موقت، بعد جانشین شاغل غایب؛ اگر هیچ‌کدام نبود
    /// پله رد می‌شود و کار نمی‌ماند. هیچ‌کس درخواست خودش را تأیید نمی‌کند، حتی به عنوان جانشین مدیرش.
    /// </summary>
    public List<ApprovalStep> ApprovalPath(int positionId, int requesterId)
    {
        var steps = new List<ApprovalStep>();
        var seen = new HashSet<int> { positionId };
        for (var next = ManagerOf(positionId); next is int id && seen.Add(id); next = ManagerOf(id)) steps.Add(StepOf(id, requesterId));
        return steps;
    }

    /// <summary>تصمیم‌گیرنده‌های یک پست در این روز؛ خود درخواست‌دهنده نمی‌آید.</summary>
    public ApprovalStep StepOf(int positionId, int? requesterId)
    {
        var all = _holders[positionId].ToList();
        if (all.Count == 0) return new ApprovalStep(positionId, [], "پست خالی است");
        var holders = all.Where(a => a.Kind != AssignmentKind.Acting).Select(a => a.EmployeeId).Distinct().ToList();
        var acting = all.Where(a => a.Kind == AssignmentKind.Acting).Select(a => a.EmployeeId).Distinct().ToList();

        List<Approver> found = [.. holders.Where(IsPresent).Select(e => new Approver(e, ApproverRole.Holder))];
        if (found.Count == 0) found = [.. acting.Where(IsPresent).Select(e => new Approver(e, ApproverRole.Acting))];
        if (found.Count == 0)
            found = [.. holders.Concat(acting).Select(e => (Away: e, Substitute: PresentSubstitute(e))).Where(x => x.Substitute is not null)
                .Select(x => new Approver(x.Substitute!.Value, ApproverRole.Substitute, x.Away)).DistinctBy(x => x.EmployeeId)];
        if (found.Count == 0) return new ApprovalStep(positionId, [], "شاغل نیست و جانشین حاضر ندارد");
        var others = found.Where(x => x.EmployeeId != requesterId).ToList();
        return others.Count > 0 ? new ApprovalStep(positionId, others, null) : new ApprovalStep(positionId, [], "تأییدکننده خود درخواست‌دهنده است");
    }

    public bool IsPresent(int employeeId) =>
        !_away.ContainsKey(employeeId) && _chart.People.GetValueOrDefault(employeeId) is { IsSuspended: false } p && !(p.LeaveDate < Date);

    /// <summary>جانشینِ جانشین هم دنبال می‌شود تا یک نفر حاضر پیدا شود.</summary>
    public int? PresentSubstitute(int employeeId)
    {
        var seen = new HashSet<int> { employeeId };
        for (var id = SubstituteOf(employeeId); id is int s && seen.Add(s); id = SubstituteOf(s))
            if (IsPresent(s)) return s;
        return null;
    }

    internal void EnsureValid()
    {
        var on = PersianDate.ToPersian(Date);
        string Unit(int id) => _chart.Units.First(u => u.Id == id) is var u && Units.TryGetValue(id, out var s) ? $"{u.Code} «{s.Title}»" : u.Code;
        string Post(int id) => _chart.Positions.First(p => p.Id == id) is var p && Positions.TryGetValue(id, out var s) ? $"{p.Code} «{s.Title}»" : p.Code;

        foreach (var (id, s) in Units)
        {
            if (s.ParentUnitId is not int parent) continue;
            if (!Units.ContainsKey(parent)) throw new DomainException($"واحد بالاتر {Unit(id)} در تاریخ {on} فعال نیست ({Unit(parent)}).");
            var seen = new HashSet<int> { id };
            for (int? up = parent; up is int x; up = Units[x].ParentUnitId)
            {
                if (!seen.Add(x)) throw new DomainException($"واحد {Unit(id)} در تاریخ {on} زیرمجموعه خودش می‌شود.");
                if (!Units.ContainsKey(x)) break; // خود آن واحد خطا می‌گیرد
            }
        }

        foreach (var (id, s) in Positions)
        {
            if (!Units.ContainsKey(s.OrgUnitId)) throw new DomainException($"واحد پست {Post(id)} در تاریخ {on} فعال نیست ({Unit(s.OrgUnitId)}).");
            if (s.IsHead && _heads[s.OrgUnitId] != id)
                throw new DomainException($"واحد {Unit(s.OrgUnitId)} در تاریخ {on} دو رئیس دارد: {Post(_heads[s.OrgUnitId])} و {Post(id)}.");
            if (s.ParentPositionId is int parent && !Positions.ContainsKey(parent))
                throw new DomainException($"پست بالاتر {Post(id)} در تاریخ {on} فعال نیست ({Post(parent)}).");
        }

        // حلقه گزارش‌دهی (با پست‌های بالاترِ دستی ممکن است پیش بیاید)
        var done = new HashSet<int>();
        foreach (var id in Positions.Keys)
        {
            var path = new HashSet<int>();
            for (int? up = id; up is int x && !done.Contains(x); up = ManagerOf(x))
                if (!path.Add(x)) throw new DomainException($"در تاریخ {on} پست {Post(id)} با چند پله به خودش گزارش می‌دهد؛ «پست بالاتر» را اصلاح کنید.");
            done.UnionWith(path);
        }
    }
}
