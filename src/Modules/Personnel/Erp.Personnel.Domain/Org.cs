using Erp.Personnel.Contracts;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;

namespace Erp.Personnel.Domain;

/// <summary>
/// واحد سازمانی (hr.OrgUnits). مشخصاتی که با زمان عوض می‌شود (عنوان، واحد بالاتر، مرکز هزینه) در وضعیت‌های تاریخ‌دار است؛
/// هر وضعیت تا وضعیت بعدی یا <see cref="EndDate"/> (آخرین روز فعالیت) معتبر است.
/// </summary>
public class OrgUnit : AggregateRoot<int>
{
    private readonly List<OrgUnitState> _states = [];

    private OrgUnit() { } // EF

    public OrgUnit(string code, DateOnly from, OrgUnitValues values)
    {
        SetCode(code);
        _states.Add(new OrgUnitState(from, values));
    }

    public string Code { get; private set; } = null!;
    public DateOnly? EndDate { get; private set; }
    public string? Notes { get; private set; }
    public IReadOnlyCollection<OrgUnitState> States => _states;

    public DateOnly StartDate => _states.Min(s => s.FromDate);

    public void Update(string code, DateOnly? endDate, string? notes)
    {
        SetCode(code);
        if (endDate is { } end && end < _states.Max(s => s.FromDate)) throw new DomainException("تاریخ پایان واحد پیش از آخرین تغییر آن است.");
        EndDate = endDate;
        Notes = Texts.Optional(notes, "توضیحات", 500);
    }

    /// <summary>وضعیت تازه از یک تاریخ؛ چارت پیش از آن تاریخ همان می‌ماند.</summary>
    public void ChangeFrom(DateOnly from, OrgUnitValues values)
    {
        Timeline.EnsureFree(_states, from, null);
        _states.Add(new OrgUnitState(from, values));
    }

    /// <summary>اصلاح یک وضعیت ثبت‌شده (و تاریخ شروعش) بدون ساختن تاریخچه.</summary>
    public void Correct(int stateId, DateOnly from, OrgUnitValues values)
    {
        var state = Timeline.Find(_states, stateId);
        Timeline.EnsureFree(_states, from, state);
        state.Set(from, values);
    }

    public void RemoveState(int stateId)
    {
        if (_states.Count == 1) throw new DomainException("تنها وضعیت واحد حذف نمی‌شود؛ خود واحد را حذف کنید.");
        _states.Remove(Timeline.Find(_states, stateId));
    }

    public OrgUnitState? At(DateOnly date) => Timeline.At(_states, EndDate, date);

    private void SetCode(string code) => Code = Texts.Required(code, "کد واحد", 20);
}

public sealed record OrgUnitValues(string Title, int? UnitTypeId, int? ParentUnitId, int? CostCenterId);

public class OrgUnitState : Entity<int>, IDatedState
{
    private OrgUnitState() { } // EF

    internal OrgUnitState(DateOnly from, OrgUnitValues v) => Set(from, v);

    public int OrgUnitId { get; private set; }
    public DateOnly FromDate { get; private set; }
    public string Title { get; private set; } = null!;
    public int? UnitTypeId { get; private set; }
    public int? ParentUnitId { get; private set; }
    public int? CostCenterId { get; private set; }

    internal void Set(DateOnly from, OrgUnitValues v)
    {
        FromDate = from;
        Title = Texts.Required(v.Title, "عنوان واحد", 150);
        (UnitTypeId, ParentUnitId, CostCenterId) = (v.UnitTypeId, v.ParentUnitId, v.CostCenterId);
    }
}

/// <summary>پست سازمانی (hr.Positions) با وضعیت‌های تاریخ‌دار: عنوان، واحد، شغل، رده، پست بالاتر، رئیس واحد و ظرفیت مصوب.</summary>
public class Position : AggregateRoot<int>
{
    private readonly List<PositionState> _states = [];

    private Position() { } // EF

    public Position(string code, DateOnly from, PositionValues values)
    {
        SetCode(code);
        _states.Add(new PositionState(from, values));
    }

    public string Code { get; private set; } = null!;
    public DateOnly? EndDate { get; private set; }
    public string? Duties { get; private set; }
    public IReadOnlyCollection<PositionState> States => _states;

    public DateOnly StartDate => _states.Min(s => s.FromDate);

    public void Update(string code, DateOnly? endDate, string? duties)
    {
        SetCode(code);
        if (endDate is { } end && end < _states.Max(s => s.FromDate)) throw new DomainException("تاریخ پایان پست پیش از آخرین تغییر آن است.");
        EndDate = endDate;
        Duties = Texts.Optional(duties, "شرح وظایف", 2000);
    }

    public void ChangeFrom(DateOnly from, PositionValues values)
    {
        Timeline.EnsureFree(_states, from, null);
        _states.Add(new PositionState(from, values));
    }

    public void Correct(int stateId, DateOnly from, PositionValues values)
    {
        var state = Timeline.Find(_states, stateId);
        Timeline.EnsureFree(_states, from, state);
        state.Set(from, values);
    }

    public void RemoveState(int stateId)
    {
        if (_states.Count == 1) throw new DomainException("تنها وضعیت پست حذف نمی‌شود؛ خود پست را حذف کنید.");
        _states.Remove(Timeline.Find(_states, stateId));
    }

    public PositionState? At(DateOnly date) => Timeline.At(_states, EndDate, date);

    private void SetCode(string code) => Code = Texts.Required(code, "کد پست", 20);
}

/// <param name="ParentPositionId">فقط اگر با قاعده (رئیس واحد، رئیس واحد بالاتر) فرق دارد.</param>
public sealed record PositionValues(string Title, int OrgUnitId, int? JobId, int? RankId, int? ParentPositionId, bool IsHead, int Headcount);

public class PositionState : Entity<int>, IDatedState
{
    private PositionState() { } // EF

    internal PositionState(DateOnly from, PositionValues v) => Set(from, v);

    public int PositionId { get; private set; }
    public DateOnly FromDate { get; private set; }
    public string Title { get; private set; } = null!;
    public int OrgUnitId { get; private set; }
    public int? JobId { get; private set; }
    public int? RankId { get; private set; }
    public int? ParentPositionId { get; private set; }
    public bool IsHead { get; private set; }
    public int Headcount { get; private set; } = 1;

    internal void Set(DateOnly from, PositionValues v)
    {
        if (v.OrgUnitId <= 0) throw new DomainException("واحد سازمانی پست الزامی است.");
        if (v.Headcount is < 1 or > 10000) throw new DomainException("ظرفیت پست باید بین ۱ و ۱۰٬۰۰۰ باشد.");
        if (v.IsHead && v.Headcount != 1) throw new DomainException("ظرفیت پست رئیس واحد فقط ۱ نفر است.");
        FromDate = from;
        Title = Texts.Required(v.Title, "عنوان پست", 150);
        (OrgUnitId, JobId, RankId, ParentPositionId, IsHead, Headcount) = (v.OrgUnitId, v.JobId, v.RankId, v.ParentPositionId, v.IsHead, v.Headcount);
    }
}

/// <summary>انتصاب کارمند به پست در یک بازه (hr.Assignments). بعد از ترک کار خودبه‌خود اثر ندارد. مزد فقط با حکم عوض می‌شود، نه با انتصاب.</summary>
public class Assignment : AggregateRoot<int>
{
    private Assignment() { } // EF

    public Assignment(int positionId, int employeeId, AssignmentKind kind, DateOnly start, DateOnly? end, string? notes)
    {
        if (employeeId <= 0) throw new DomainException("کارمند الزامی است.");
        EmployeeId = employeeId;
        Update(positionId, kind, start, end, notes);
    }

    public int PositionId { get; private set; }
    public int EmployeeId { get; private set; }
    public AssignmentKind Kind { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public string? Notes { get; private set; }

    public void Update(int positionId, AssignmentKind kind, DateOnly start, DateOnly? end, string? notes)
    {
        if (positionId <= 0) throw new DomainException("پست سازمانی الزامی است.");
        if (!Enum.IsDefined(kind)) throw new DomainException("نوع انتصاب معتبر نیست.");
        if (end < start) throw new DomainException("تاریخ پایان انتصاب پیش از شروع آن است.");
        (PositionId, Kind, StartDate, EndDate) = (positionId, kind, start, end);
        Notes = Texts.Optional(notes, "توضیحات", 300);
    }

    /// <summary>بستن انتصاب باز در یک تاریخ (مثلاً روز پیش از انتصاب بعدی).</summary>
    public void Close(DateOnly end) => Update(PositionId, Kind, StartDate, end, Notes);
}

/// <summary>جانشین یک کارمند در یک بازه (hr.Substitutes)؛ در این بازه کارهای او به جانشین می‌رسد.</summary>
public class Substitute : AggregateRoot<int>
{
    private Substitute() { } // EF

    public Substitute(int employeeId, int substituteId, DateOnly start, DateOnly? end, string? reason) => Update(employeeId, substituteId, start, end, reason);

    public int EmployeeId { get; private set; }
    public int SubstituteId { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public string? Reason { get; private set; }

    public void Update(int employeeId, int substituteId, DateOnly start, DateOnly? end, string? reason)
    {
        if (employeeId <= 0) throw new DomainException("کارمند الزامی است.");
        if (substituteId <= 0) throw new DomainException("جانشین الزامی است.");
        if (employeeId == substituteId) throw new DomainException("کارمند نمی‌تواند جانشین خودش باشد.");
        if (end < start) throw new DomainException("تاریخ پایان جانشینی پیش از شروع آن است.");
        (EmployeeId, SubstituteId, StartDate, EndDate) = (employeeId, substituteId, start, end);
        Reason = Texts.Optional(reason, "علت", 200);
    }
}

public interface IDatedState
{
    int Id { get; }
    DateOnly FromDate { get; }
}

internal static class Timeline
{
    public static T? At<T>(IEnumerable<T> states, DateOnly? end, DateOnly date) where T : class, IDatedState =>
        end < date ? null : states.Where(s => s.FromDate <= date).MaxBy(s => s.FromDate);

    public static T Find<T>(IEnumerable<T> states, int id) where T : class, IDatedState =>
        states.FirstOrDefault(s => s.Id == id) ?? throw new NotFoundException("این وضعیت پیدا نشد؛ صفحه را تازه کنید.");

    public static void EnsureFree<T>(IEnumerable<T> states, DateOnly from, T? self) where T : class, IDatedState
    {
        if (states.Any(s => !ReferenceEquals(s, self) && s.FromDate == from))
            throw new DomainException($"از تاریخ {PersianDate.ToPersian(from)} تغییری ثبت شده است؛ همان را اصلاح کنید.");
    }

    public static bool Overlaps(DateOnly s1, DateOnly? e1, DateOnly s2, DateOnly? e2) =>
        s1 <= (e2 ?? DateOnly.MaxValue) && s2 <= (e1 ?? DateOnly.MaxValue);
}
