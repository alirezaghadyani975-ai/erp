using System.Text.RegularExpressions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Forms.Domain;

/// <summary>فرایندی که خود شرکت طراحی کرده (wf.Processes)؛ مثل فرم‌ساز طرح در حال ویرایش و نسخه‌های تغییرناپذیر دارد.</summary>
public class BusinessProcess : AggregateRoot<int>
{
    private readonly List<ProcessVersion> _versions = [];

    private BusinessProcess() { } // EF

    public BusinessProcess(string code, string title, string? description, string subject, ProcessDefinition draft, int userId, DateTime nowUtc)
    {
        (Code, Subject, CreatedBy, CreatedAt) = (code, subject, userId, nowUtc);
        SaveDraft(title, description, draft);
        Revision = 1;
    }

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string? Description { get; private set; }
    /// <summary>form:کد فرم شرکت، یا نام فرم برنامه (Quote، Payment، ...).</summary>
    public string Subject { get; private set; } = null!;
    public bool IsActive { get; private set; } = true;
    public string DraftJson { get; private set; } = null!;
    public int Revision { get; private set; }
    public int? CurrentVersion { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public IReadOnlyCollection<ProcessVersion> Versions => _versions;

    public ProcessVersion? Published => _versions.FirstOrDefault(v => v.VersionNo == CurrentVersion);
    public bool HasUnpublishedChanges => Published?.DefinitionJson != DraftJson;

    public void SaveDraft(string title, string? description, ProcessDefinition draft)
    {
        Title = PersianText.NormalizeOrNull(title) ?? throw new DomainException("عنوان فرایند الزامی است.");
        if (Title.Length > 100) throw new DomainException("عنوان فرایند حداکثر ۱۰۰ نویسه است.");
        Description = PersianText.NormalizeOrNull(description);
        if (Description?.Length > 500) throw new DomainException("توضیح فرایند حداکثر ۵۰۰ نویسه است.");
        draft.Normalize();
        DraftJson = draft.ToJson();
        Revision++;
    }

    public ProcessVersion Publish(FormDefinition subject, int userId, DateTime nowUtc)
    {
        var errors = ProcessDefinition.Parse(DraftJson).Errors(subject);
        if (errors.Count > 0) throw new DomainException($"فرایند هنوز آماده انتشار نیست:\n{string.Join("\n", errors.Select(e => e.Text))}");
        if (!HasUnpublishedChanges) throw new DomainException($"از نسخه {CurrentVersion} تا حالا چیزی عوض نشده است.");
        var version = new ProcessVersion(_versions.Count == 0 ? 1 : _versions.Max(v => v.VersionNo) + 1, DraftJson, userId, nowUtc);
        _versions.Add(version);
        (CurrentVersion, IsActive) = (version.VersionNo, true);
        return version;
    }

    /// <summary>فرایند غیرفعال کار تازه نمی‌گیرد؛ کارهای در جریان تا آخر می‌روند.</summary>
    public void SetActive(bool active) => IsActive = active;
}

public class ProcessVersion : Entity<int>
{
    private ProcessVersion() { } // EF

    internal ProcessVersion(int no, string json, int userId, DateTime nowUtc) => (VersionNo, DefinitionJson, PublishedBy, PublishedAt) = (no, json, userId, nowUtc);

    public int ProcessId { get; private set; }
    public int VersionNo { get; private set; }
    public string DefinitionJson { get; private set; } = null!;
    public int PublishedBy { get; private set; }
    public DateTime PublishedAt { get; private set; }
}

public enum InstanceStatus : byte { Running = 1, Completed = 2, Cancelled = 3 }

public enum ResultKind : byte { Approved = 1, Rejected = 2, Neutral = 3 }

public enum TokenStatus : byte { Active = 1, Passed = 2, Cancelled = 3 }

public enum TaskState : byte { Waiting = 0, Open = 1, Done = 2, Cancelled = 3 }

public enum TaskUserKind : byte { Owner = 1, Acting = 2, Substitute = 3, Delegate = 4, Escalated = 5 }

public enum EventKind : byte { Started = 1, Decided = 2, Automatic = 3, Moved = 4, Overdue = 5, Ended = 6, Cancelled = 7, Note = 8 }

/// <summary>یک نفر که کاری به او می‌رسد: کارمند (با یا بی کاربر برنامه) یا فقط کاربر.</summary>
public sealed record Assignee(int? EmployeeId, int? UserId, string Name, TaskUserKind Kind = TaskUserKind.Owner)
{
    public bool Is(Assignee other) => (EmployeeId is not null && EmployeeId == other.EmployeeId) || (UserId is not null && UserId == other.UserId);
}

/// <summary>یک کار با عنوان مسئولش و کسانی که هر کدام می‌توانند انجامش دهند.</summary>
public sealed record AssigneeSlot(string? Role, IReadOnlyList<Assignee> People);

/// <summary>کسی که الان کاری انجام می‌دهد؛ برنامه (کار زمان‌بندی‌شده) UserId ندارد.</summary>
public sealed record Actor(int? UserId, int? EmployeeId, string? Name)
{
    public static readonly Actor System = new(null, null, "برنامه");
}

/// <summary>یک بار اجرای فرایند روی یک رکورد (wf.Instances).</summary>
public class ProcessInstance : AggregateRoot<long>
{
    private readonly List<ProcessToken> _tokens = [];
    private readonly List<ProcessTask> _tasks = [];
    private readonly List<ProcessEvent> _events = [];

    private ProcessInstance() { } // EF

    public ProcessInstance(int processId, int versionNo, string entity, long entityId, string title, Actor starter, int? requesterId, long? parentTokenId, DateTime nowUtc)
    {
        (ProcessId, VersionNo, EntityName, EntityId, Title) = (processId, versionNo, entity, entityId, title);
        (StartedBy, StartedByName, RequesterId, ParentTokenId, StartedAt) = (starter.UserId ?? 0, starter.Name, requesterId, parentTokenId, nowUtc);
        Status = InstanceStatus.Running;
    }

    public int ProcessId { get; private set; }
    public int VersionNo { get; private set; }
    public string EntityName { get; private set; } = null!;
    public long EntityId { get; private set; }
    public string Title { get; private set; } = null!;
    public int StartedBy { get; private set; }
    public string? StartedByName { get; private set; }
    public int? RequesterId { get; private set; }
    public DateTime StartedAt { get; private set; }
    public InstanceStatus Status { get; private set; }
    public ResultKind? ResultKind { get; private set; }
    public string? ResultTitle { get; private set; }
    public DateTime? EndedAt { get; private set; }
    public string? DataJson { get; private set; }
    public bool LocksRecord { get; private set; }
    public long? ParentTokenId { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyCollection<ProcessToken> Tokens => _tokens;
    public IReadOnlyCollection<ProcessTask> Tasks => _tasks;
    public IReadOnlyCollection<ProcessEvent> Events => _events;

    public bool IsRunning => Status == InstanceStatus.Running;
    public IEnumerable<ProcessToken> Active => _tokens.Where(t => t.Status == TokenStatus.Active);

    public void SetData(string? json) => DataJson = json;
    public void SetError(string? text) => Error = text is { Length: > 1000 } ? text[..1000] : text;

    internal ProcessToken Enter(string node, string? from, DateTime nowUtc)
    {
        var t = new ProcessToken(node, from, nowUtc);
        _tokens.Add(t);
        return t;
    }

    internal ProcessTask AddTask(ProcessToken token, ProcessNode node, AssigneeSlot slot, int order, bool open, DateTime nowUtc)
    {
        var t = new ProcessTask(token, node, slot, order, open, nowUtc);
        _tasks.Add(t);
        return t;
    }

    public void Log(EventKind kind, string text, DateTime nowUtc, Actor? by = null, string? node = null, string? note = null) => _events.Add(new ProcessEvent(kind, text, nowUtc, by, node, note));

    internal void Finish(InstanceStatus status, ResultKind? kind, string? title, bool locks, DateTime nowUtc)
    {
        foreach (var t in Active.ToList()) t.Leave(TokenStatus.Cancelled, nowUtc);
        foreach (var t in _tasks.Where(t => t.State is TaskState.Open or TaskState.Waiting)) t.Cancel();
        (Status, ResultKind, ResultTitle, LocksRecord, EndedAt, Error) = (status, kind, title, locks, nowUtc, null);
    }

    /// <summary>باز کردن رکوردی که بعد از تأیید قفل مانده است.</summary>
    public void Unlock() => LocksRecord = false;
}

public class ProcessToken : Entity<long>
{
    private ProcessToken() { } // EF

    internal ProcessToken(string node, string? from, DateTime nowUtc) => (NodeKey, FromKey, EnteredAt, Status) = (node, from, nowUtc, TokenStatus.Active);

    public long InstanceId { get; private set; }
    public string NodeKey { get; private set; } = null!;
    /// <summary>مرحله قبلی؛ null = شروع.</summary>
    public string? FromKey { get; private set; }
    public TokenStatus Status { get; private set; }
    public DateTime EnteredAt { get; private set; }
    public DateTime? LeftAt { get; private set; }
    public DateTime? DueAt { get; internal set; }

    internal void Leave(TokenStatus status, DateTime nowUtc) => (Status, LeftAt) = (status, nowUtc);
}

public class ProcessTask : Entity<long>
{
    private readonly List<ProcessTaskUser> _users = [];

    private ProcessTask() { } // EF

    internal ProcessTask(ProcessToken token, ProcessNode node, AssigneeSlot slot, int order, bool open, DateTime nowUtc)
    {
        (Token, NodeKey, Title, OrderNo, Role, CreatedAt) = (token, node.Key, node.Title, order, slot.Role is { Length: > 200 } r ? r[..200] : slot.Role, nowUtc);
        foreach (var p in slot.People) _users.Add(new ProcessTaskUser(p));
        if (open) Open(node.DueHours, nowUtc);
    }

    public long InstanceId { get; private set; }
    public long TokenId { get; private set; }
    public ProcessToken Token { get; private set; } = null!;
    public string NodeKey { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public int OrderNo { get; private set; }
    public TaskState State { get; private set; }
    public string? Role { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? OpenedAt { get; private set; }
    public DateTime? DueAt { get; private set; }
    public DateTime? LateAt { get; private set; }
    public DateTime? DoneAt { get; private set; }
    public int? DoneBy { get; private set; }
    public string? DoneByName { get; private set; }
    public string? OutcomeKey { get; private set; }
    public string? OutcomeTitle { get; private set; }
    public string? Note { get; private set; }
    public IReadOnlyCollection<ProcessTaskUser> Users => _users;

    public string People => string.Join("، ", _users.Select(u => u.Name).Distinct());

    internal void Open(int? dueHours, DateTime nowUtc) => (State, OpenedAt, DueAt) = (TaskState.Open, nowUtc, dueHours is int h ? nowUtc.AddHours(h) : null);

    internal void Cancel() => State = TaskState.Cancelled;

    internal void Decide(NodeOutcome outcome, string? note, Actor by, DateTime nowUtc) =>
        (State, DoneAt, DoneBy, DoneByName, OutcomeKey, OutcomeTitle, Note) = (TaskState.Done, nowUtc, by.UserId, by.Name, outcome.Key, outcome.Title, note);

    /// <summary>جایگزین کردن مسئول‌ها (ارجاع یا جابه‌جایی توسط مدیر فرایند).</summary>
    public void Reassign(IEnumerable<Assignee> people)
    {
        if (State is not (TaskState.Open or TaskState.Waiting)) throw new DomainException("این کار دیگر باز نیست.");
        _users.Clear();
        foreach (var p in people) _users.Add(new ProcessTaskUser(p));
        if (_users.Count == 0) throw new DomainException("کسی برای این کار انتخاب نشده است.");
    }

    internal void Late(IEnumerable<Assignee> more, DateTime nowUtc)
    {
        LateAt = nowUtc;
        foreach (var p in more.Where(p => !_users.Any(u => u.Person.Is(p)))) _users.Add(new ProcessTaskUser(p with { Kind = TaskUserKind.Escalated }));
    }
}

public class ProcessTaskUser : Entity<long>
{
    private ProcessTaskUser() { } // EF

    internal ProcessTaskUser(Assignee p) => (EmployeeId, UserId, Name, Kind) = (p.EmployeeId, p.UserId, p.Name, p.Kind);

    public long TaskId { get; private set; }
    public int? EmployeeId { get; private set; }
    public int? UserId { get; private set; }
    public string Name { get; private set; } = null!;
    public TaskUserKind Kind { get; private set; }

    public Assignee Person => new(EmployeeId, UserId, Name, Kind);
}

/// <summary>سرگذشت فرایند به زبان کاربر.</summary>
public class ProcessEvent : Entity<long>
{
    private ProcessEvent() { } // EF

    internal ProcessEvent(EventKind kind, string text, DateTime nowUtc, Actor? by, string? node, string? note) =>
        (Kind, Text, At, UserId, UserName, NodeKey, Note) = (kind, text.Length > 1000 ? text[..1000] : text, nowUtc, by?.UserId, by?.Name, node, note);

    public long InstanceId { get; private set; }
    public DateTime At { get; private set; }
    public EventKind Kind { get; private set; }
    public string? NodeKey { get; private set; }
    public int? UserId { get; private set; }
    public string? UserName { get; private set; }
    public string Text { get; private set; } = null!;
    public string? Note { get; private set; }
}

/// <summary>اعلان به یک کاربر (wf.Notices).</summary>
public class ProcessNotice : Entity<long>
{
    private ProcessNotice() { } // EF

    public ProcessNotice(int userId, ProcessInstance? instance, string text, string? url, DateTime nowUtc) =>
        (UserId, Instance, Text, Url, CreatedAt) = (userId, instance, text.Length > 500 ? text[..500] : text, url, nowUtc);

    public int UserId { get; private set; }
    public long? InstanceId { get; private set; }
    public ProcessInstance? Instance { get; private set; }
    public string Text { get; private set; } = null!;
    public string? Url { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ReadAt { get; private set; }

    public void Read(DateTime nowUtc) => ReadAt ??= nowUtc;
}

/// <summary>پرس‌وجوی دلخواه شرکت (frm.Queries).</summary>
public class FormQuery : AggregateRoot<int>
{
    private FormQuery() { } // EF

    public FormQuery(string code, int userId, DateTime nowUtc) => (Code, CreatedBy, CreatedAt) = (code, userId, nowUtc);

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string? Description { get; private set; }
    public string SqlText { get; private set; } = null!;
    public string ShapeJson { get; private set; } = null!;
    public bool IsActive { get; private set; } = true;
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public QueryShape Shape => FormJson.Read<QueryShape>(ShapeJson);

    public void Update(string title, string? description, string sql, QueryShape shape, bool active)
    {
        Title = PersianText.NormalizeOrNull(title) ?? throw new DomainException("عنوان پرس‌وجو الزامی است.");
        if (Title.Length > 100) throw new DomainException("عنوان پرس‌وجو حداکثر ۱۰۰ نویسه است.");
        Description = PersianText.NormalizeOrNull(description);
        SqlText = string.IsNullOrWhiteSpace(sql) ? throw new DomainException("متن SQL خالی است.") : sql.Trim();
        foreach (var p in shape.Inputs)
        {
            if (!QueryShape.IsName(p.Name)) throw new DomainException($"نام ورودی «{p.Name}» فقط با حروف لاتین، رقم و زیرخط است.");
            p.Title = PersianText.NormalizeOrNull(p.Title) ?? p.Name;
        }
        if (shape.Inputs.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new DomainException("دو ورودی هم‌نام است.");
        (ShapeJson, IsActive) = (FormJson.Write(shape), active);
    }
}

/// <summary>ورودی یا ستون خروجی پرس‌وجو. نوع: متن، عدد، مبلغ، تاریخ، بله/خیر یا یکی از مرجع‌ها (شناسه).</summary>
public sealed class QueryField
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public FieldType Type { get; set; } = FieldType.Text;
    /// <summary>ستون مرجع: نام ستونی که عنوانش را دارد.</summary>
    public string? TitleColumn { get; set; }
    public bool Optional { get; set; }
}

public sealed partial class QueryShape
{
    public List<QueryField> Inputs { get; set; } = [];
    public List<QueryField> Outputs { get; set; } = [];

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,60}$")]
    private static partial Regex NamePattern();

    public static bool IsName(string name) => NamePattern().IsMatch(name);
}

/// <summary>وب‌سرویس بیرونی (frm.Connections)؛ کلید محرمانه رمزشده است.</summary>
public class FormConnection : AggregateRoot<int>
{
    private FormConnection() { } // EF

    public FormConnection(string code) => Code = code;

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string BaseUrl { get; private set; } = null!;
    public string? HeaderName { get; private set; }
    public string? SecretData { get; private set; }
    public bool IsActive { get; private set; } = true;

    /// <param name="secretData">رمزشده؛ null = دست نزن، خالی = پاک کن.</param>
    public void Update(string title, string baseUrl, string? headerName, string? secretData, bool active)
    {
        Title = PersianText.NormalizeOrNull(title) ?? throw new DomainException("عنوان وب‌سرویس الزامی است.");
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new DomainException("آدرس وب‌سرویس باید با http یا https شروع شود.");
        if (!string.IsNullOrEmpty(uri.UserInfo)) throw new DomainException("نام و رمز را در آدرس ننویسید؛ در کلید محرمانه بگذارید.");
        BaseUrl = uri.ToString().TrimEnd('/');
        HeaderName = string.IsNullOrWhiteSpace(headerName) ? null : headerName.Trim();
        if (HeaderName is not null && !HeaderName.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new DomainException("نام سربرگ فقط حروف لاتین، رقم و خط تیره است.");
        if (secretData is not null) SecretData = secretData.Length == 0 ? null : secretData;
        IsActive = active;
    }
}
