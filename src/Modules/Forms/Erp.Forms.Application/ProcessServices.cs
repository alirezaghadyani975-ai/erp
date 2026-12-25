using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

// ---------------------------------------------------------------------- طراحی

public sealed record ProcessListItemDto(int Id, string Title, string? Description, string Subject, string SubjectTitle, bool IsActive, int? CurrentVersion, bool HasChanges, int Running, int Total);

/// <param name="SubjectForm">فیلدهای فرم موضوع.</param>
/// <param name="SubjectUrl">صفحه فهرست فرم موضوع.</param>
/// <param name="GateTitle">کار بعدی که می‌شود تا تأیید بسته بماند؛ خالی = این فرم ندارد.</param>
public sealed record ProcessDesignDto(int Id, string Title, string? Description, string Subject, string SubjectTitle, string SubjectUrl, FormDefinition SubjectForm, string? GateTitle, bool IsActive, int? CurrentVersion,
    bool HasChanges, int Running, ProcessDefinition Definition);

public sealed record SaveProcessDraftRequest(string Title, string? Description, ProcessDefinition Definition);

/// <summary>فرمی که می‌شود رویش فرایند ساخت.</summary>
public sealed record SubjectOptionDto(string Key, string Title, string Group);

/// <summary>گزینه‌های انتخاب مسئول.</summary>
public sealed record AssigneeOptionsDto(List<AssigneeRef> Positions, List<AssigneeRef> Units, List<AssigneeRef> Employees, List<AssigneeRef> Users, List<AssigneeRef> Roles, List<AssigneeRef> Ranks);

/// <summary>یک تصمیم در آزمایش: چندمین کار و کدام دکمه.</summary>
public sealed record SimulationChoice(int Task, string Outcome);

public sealed record SimulationTaskDto(int Index, string Node, string Title, string? Role, string People, bool Open, List<NodeOutcome> Outcomes);

/// <param name="Log">سرگذشت تا اینجا.</param>
/// <param name="Visited">مرحله‌هایی که رفته؛ <paramref name="Active"/> جایی که الان هست.</param>
public sealed record SimulationDto(List<(EventKind Kind, string Text, string? User)> Log, List<SimulationTaskDto> Tasks, HashSet<string> Visited, HashSet<string> Active, HashSet<string> Walked, string? Result, ResultKind? ResultKind, string? Error);

/// <summary>طراحی فرایند: ساخت از الگو، ذخیره طرح، آزمایش بدون ثبت، انتشار نسخه.</summary>
public class ProcessDesignService(IFormsDbContext db, SubjectReader subjects, ActionRunner actions, AssigneeResolver resolver, IUserDirectory users, IAccessControl access, ICurrentUser user, TimeProvider clock, IWorkCalendar calendar)
{
    public async Task<List<ProcessListItemDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var counts = await db.Instances.GroupBy(i => i.ProcessId).Select(g => new { g.Key, Total = g.Count(), Running = g.Count(i => i.Status == InstanceStatus.Running) }).ToDictionaryAsync(x => x.Key, ct);
        var forms = await db.Forms.AsNoTracking().ToDictionaryAsync(f => SubjectReader.KeyOfForm(f.Code), f => f.Title, ct);
        var rows = await db.Processes.AsNoTracking().OrderBy(p => p.Title).Select(p => new
        {
            p.Id, p.Title, p.Description, p.Subject, p.IsActive, p.CurrentVersion, Changed = !db.ProcessVersions.Any(v => v.ProcessId == p.Id && v.VersionNo == p.CurrentVersion && v.DefinitionJson == p.DraftJson)
        }).ToListAsync(ct);
        return rows.Select(p => new ProcessListItemDto(p.Id, p.Title, p.Description, p.Subject, BuiltInSubject.Find(p.Subject)?.Title ?? forms.GetValueOrDefault(p.Subject) ?? "فرم حذف‌شده", p.IsActive, p.CurrentVersion, p.Changed,
            counts.GetValueOrDefault(p.Id)?.Running ?? 0, counts.GetValueOrDefault(p.Id)?.Total ?? 0)).ToList();
    }

    public async Task<List<SubjectOptionDto>> SubjectsAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var forms = await db.Forms.AsNoTracking().Where(f => f.CurrentVersion != null).OrderBy(f => f.Title).Select(f => new { f.Code, f.Title }).ToListAsync(ct);
        return [.. forms.Select(f => new SubjectOptionDto(SubjectReader.KeyOfForm(f.Code), f.Title, "فرم‌های شرکت")), .. BuiltInSubject.All.Select(b => new SubjectOptionDto(b.Entity, b.Title, "فرم‌های برنامه"))];
    }

    public async Task<ProcessDesignDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var p = await LoadAsync(id, false, ct);
        var (title, form, gate) = await subjects.DescribeAsync(p.Subject, ct);
        var url = BuiltInSubject.Find(p.Subject) is { } b ? b.Entity == "StockDoc" ? "/inventory/receipts" : b.Url : $"/f/{p.Subject[5..]}";
        return new ProcessDesignDto(p.Id, p.Title, p.Description, p.Subject, title, url, form, gate, p.IsActive, p.CurrentVersion, p.HasUnpublishedChanges,
            await db.Instances.CountAsync(i => i.ProcessId == id && i.Status == InstanceStatus.Running, ct), ProcessDefinition.Parse(p.DraftJson));
    }

    /// <param name="template">کلید <see cref="ProcessTemplates"/>؛ خالی = فرایند خالی.</param>
    public async Task<int> CreateAsync(string title, string subject, string? template, int? copyFrom, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var (_, form, gate) = await subjects.DescribeAsync(subject, ct);
        var definition = copyFrom is int source ? ProcessDefinition.Parse((await LoadAsync(source, false, ct)).DraftJson)
            : template is null ? new ProcessDefinition() : ProcessTemplates.Build(template, form);
        if (definition.Owners.Count == 0 && (await users.UsersAsync(ct)).FirstOrDefault(u => u.Id == access.UserId) is { } me) definition.Owners.Add(new AssigneeRef(me.Id, me.Name));
        if (copyFrom is null && gate is not null) definition.Gate = true;
        var process = new BusinessProcess("p" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray())[..8], title, null, subject, definition, user.UserId, clock.GetUtcNow().UtcDateTime);
        await EnsureUniqueAsync(process, ct);
        db.Add(process);
        await db.SaveChangesAsync(ct);
        return process.Id;
    }

    public async Task SaveDraftAsync(int id, SaveProcessDraftRequest r, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var process = await LoadAsync(id, true, ct);
        process.SaveDraft(r.Title, r.Description, r.Definition);
        await EnsureUniqueAsync(process, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <returns>شماره نسخه.</returns>
    public async Task<int> PublishAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var process = await LoadAsync(id, true, ct);
        var (_, form, gate) = await subjects.DescribeAsync(process.Subject, ct);
        var definition = ProcessDefinition.Parse(process.DraftJson);
        if (BuiltInSubject.Find(process.Subject) is not null) DemandReadOnlySubject(definition, form);
        if (definition.Gate && gate is null) throw new DomainException("برای این فرم کار بعدی‌ای نیست که بسته بماند.");
        await actions.DemandAsync(definition.Nodes.SelectMany(n => n.Steps).ToList(), ct);
        // دو فرایند خودکار روی یک فرم: معلوم نیست کدام شروع شود، مگر شرط شروعشان جدا باشد
        if (definition.Start == StartMode.OnCreate && definition.StartWhen is null or { IsEmpty: true })
            foreach (var other in await db.Processes.AsNoTracking().Include(p => p.Versions).Where(p => p.Id != id && p.Subject == process.Subject && p.IsActive && p.CurrentVersion != null).ToListAsync(ct))
                if (ProcessDefinition.Parse(other.Published!.DefinitionJson) is { Start: StartMode.OnCreate, StartWhen: null or { IsEmpty: true } })
                    throw new DomainException($"فرایند «{other.Title}» هم با ثبت همین فرم خودکار شروع می‌شود؛ برای یکی شرط شروع بگذارید یا غیرفعالش کنید.");
        var version = process.Publish(form, user.UserId, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return version.VersionNo;
    }

    /// <summary>فیلدهای فرم‌های خود برنامه از فرایند عوض نمی‌شوند؛ فقط فیلدهای خود فرایند.</summary>
    private static void DemandReadOnlySubject(ProcessDefinition definition, FormDefinition form)
    {
        var keys = form.Fields.Select(f => f.Key).ToHashSet();
        foreach (var n in definition.Nodes)
        {
            var touched = n.Fields.Where(f => f.Value is FieldAccess.Edit or FieldAccess.Required).Select(f => f.Key)
                .Concat(n.Steps.SelectMany(s => s.Outputs.Values.Append(s.Kind is StepKind.SetField or StepKind.CreateRecord or StepKind.Voucher ? s.Target : null).OfType<string>()));
            if (touched.FirstOrDefault(keys.Contains) is { } key) throw new DomainException($"مرحله «{n.Title}» می‌خواهد «{form.Find(key)!.Title}» را عوض کند؛ فیلدهای فرم خود برنامه فقط در خود آن فرم عوض می‌شوند. برای نتیجه، یک فیلد در «اطلاعات فرایند» بسازید.");
        }
    }

    public async Task SetActiveAsync(int id, bool active, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        (await LoadAsync(id, true, ct)).SetActive(active);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var process = await LoadAsync(id, true, ct);
        if (await db.Instances.AnyAsync(i => i.ProcessId == id, ct)) throw new DomainException($"فرایند «{process.Title}» اجرا شده و سابقه‌اش می‌ماند؛ به‌جای حذف، غیرفعالش کنید.");
        foreach (var v in process.Versions) db.Remove(v);
        db.Remove(process);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>پست، واحد، کارمند، کاربر، نقش و رده برای انتخاب مسئول.</summary>
    public async Task<AssigneeOptionsDto> OptionsAsync(CancellationToken ct)
    {
        access.DemandAny(FormsPermissions.Process, FormsPermissions.Design);
        var refs = await db.References.Where(r => r.IsActive && (r.Kind == FieldType.Employee || r.Kind == FieldType.OrgUnit || (r.Kind == FieldType.Lookup && r.Source == "org_rank"))).ToListAsync(ct);
        List<AssigneeRef> Of(FieldType kind) => refs.Where(r => r.Kind == kind).OrderBy(r => r.Title).Select(r => new AssigneeRef(r.Id, r.Title)).ToList();
        return new AssigneeOptionsDto(await db.PositionsAsync(ct), Of(FieldType.OrgUnit), Of(FieldType.Employee), (await users.UsersAsync(ct)).Select(u => new AssigneeRef(u.Id, u.Name)).ToList(), await users.RolesAsync(ct), Of(FieldType.Lookup));
    }

    /// <summary>
    /// اجرای آزمایشی طرح ذخیره‌نشده، از اول با همه تصمیم‌های تا اینجا. مسئول‌ها واقعی پیدا می‌شوند ولی چیزی ثبت، ساخته یا فرستاده نمی‌شود.
    /// </summary>
    public async Task<SimulationDto> SimulateAsync(ProcessDefinition definition, FormDefinition subject, FormValues values, int? requesterId, string? requesterName, List<SimulationChoice> choices, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        var host = new Simulator(actions, resolver, clock.GetUtcNow().UtcDateTime);
        var form = definition.Merge(subject.With(await calendar.GetAsync(ct)));
        var instance = new ProcessInstance(0, 0, "test", 0, "فرم آزمایشی", new Actor(null, requesterId, requesterName ?? "درخواست‌کننده"), requesterId, null, host.NowUtc);
        var run = new ProcessRun(instance, definition, form, FormEngine.Clean(form, values), new Actor(null, requesterId, requesterName ?? "درخواست‌کننده"))
        {
            Extra = new Dictionary<string, string?> { ["NO"] = "000001", ["TITLE"] = "فرم آزمایشی", ["DATE"] = PersianDate.ToPersian(host.Today), ["USER"] = requesterName, ["REQUESTER"] = requesterName, ["TODAY"] = PersianDate.ToPersian(host.Today) },
        };
        string? error = null;
        try
        {
            await new ProcessEngine(host).StartAsync(run, ct);
            foreach (var choice in choices)
            {
                host.Advance();
                var task = instance.Tasks.ElementAtOrDefault(choice.Task);
                if (task is not { State: TaskState.Open }) break;
                var who = task.Users.FirstOrDefault();
                run.Actor = new Actor(who?.UserId ?? 0, who?.EmployeeId, who?.Name);
                await new ProcessEngine(host).DecideAsync(run, task, choice.Outcome, "آزمایش", ct);
            }
        }
        catch (DomainException ex) { error = ex.Message; }
        return new SimulationDto(instance.Events.Select(e => (e.Kind, e.Text, e.UserName)).ToList(),
            instance.Tasks.Select((t, i) => new SimulationTaskDto(i, t.NodeKey, t.Title, t.Role, t.People, t.State == TaskState.Open, definition.Find(t.NodeKey)?.Outcomes ?? [])).Where(t => t.Open || instance.Tasks.ElementAt(t.Index).State == TaskState.Waiting).ToList(),
            instance.Tokens.Where(t => t.Status != TokenStatus.Active).Select(t => t.NodeKey).ToHashSet(), instance.Active.Select(t => t.NodeKey).ToHashSet(), ProcessTaskService.WalkedOf(instance), instance.ResultTitle, instance.ResultKind, error);
    }

    private sealed class Simulator(ActionRunner actions, AssigneeResolver resolver, DateTime now) : IProcessHost
    {
        private DateTime _now = now;
        public DateTime NowUtc => _now;
        public DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(_now));
        public void Advance() => _now = _now.AddMinutes(1);

        public Task<List<AssigneeSlot>> ResolveAsync(AssigneeRule rule, ProcessRun run, CancellationToken ct) =>
            resolver.ResolveAsync(rule, run.Scope, run.Instance.RequesterId, new Assignee(run.Instance.RequesterId, null, run.Instance.StartedByName ?? ""), key => ProcessRuntime.ActorOf(run, key), Today, ct);

        public Task<List<Assignee>> ManagersOfAsync(IReadOnlyCollection<ProcessTaskUser> people, CancellationToken ct) => Task.FromResult<List<Assignee>>([]);

        public async Task RunStepsAsync(ProcessNode node, ProcessRun run, CancellationToken ct)
        {
            var result = await actions.RunAsync(node.Steps, new ActionContext { Definition = run.Form, Values = run.Values, Extra = run.Extra!.ToDictionary(), Preview = true, Run = run, Date = Today }, ct);
            run.Values = result.Values;
            foreach (var m in result.Messages) run.Instance.Log(EventKind.Automatic, m.Text, NowUtc, null, node.Key);
        }

        public Task<ChildState> StartChildAsync(ProcessNode node, ProcessToken token, ProcessRun run, CancellationToken ct)
        {
            run.Instance.Log(EventKind.Automatic, $"{node.Title}: اینجا فرم زیرمجموعه ساخته می‌شود و فرایند تا پایانش صبر می‌کند (در آزمایش تأییدشده حساب شد)", NowUtc, null, node.Key);
            return Task.FromResult(ChildState.Approved);
        }

        public Task NotifyAsync(IReadOnlyCollection<Assignee> people, string text, ProcessRun run, CancellationToken ct) => Task.CompletedTask;
        public Task EndedAsync(ProcessRun run, CancellationToken ct) => Task.CompletedTask;
    }

    private async Task<BusinessProcess> LoadAsync(int id, bool track, CancellationToken ct) =>
        await (track ? db.Processes : db.Processes.AsNoTracking()).Include(p => p.Versions).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("فرایند پیدا نشد.");

    private async Task EnsureUniqueAsync(BusinessProcess process, CancellationToken ct)
    {
        if (await db.Processes.AnyAsync(p => p.Id != process.Id && p.Title == process.Title, ct)) throw new DomainException($"فرایند «{process.Title}» قبلاً ساخته شده است.");
    }
}

// ---------------------------------------------------------------------- کارتابل

public enum InboxView : byte { Open = 1, Done = 2, Mine = 3 }

/// <param name="WaitingFor">در «درخواست‌های من»: کار الان پیش کیست.</param>
public sealed record InboxItemDto(long TaskId, long InstanceId, string Title, string Step, string Process, string? Requester, DateTime At, DateTime? DueAt, bool Late, string? Outcome, ResultKind? Result, string? WaitingFor, string Url);

public sealed record InboxDto(List<InboxItemDto> Items, bool More, int OpenCount, List<string> Processes);

public sealed record ProcessEventDto(DateTime At, EventKind Kind, string Text, string? UserName, string? Note);

/// <summary>جای هر کار باز: چه کسی و چه وقت.</summary>
public sealed record OpenTaskDto(long Id, string Title, string? Role, string People, DateTime? Since, DateTime? DueAt, bool Waiting, bool Mine);

/// <summary>وضعیت فرایند یک رکورد برای نوار بالای فرم و صفحه پیگیری.</summary>
/// <param name="StartTitle">دکمه شروع، اگر الان می‌شود فرستادش.</param>
/// <param name="Locked">خود فرم اصلاح و حذف نمی‌شود.</param>
public sealed record ProcessStateDto(long? InstanceId, string? Process, InstanceStatus? Status, string? Result, ResultKind? ResultKind, DateTime? StartedAt, string? StartedBy, List<OpenTaskDto> Tasks, string? StartTitle, bool Locked = false);

/// <param name="Fields">دسترسی فیلدها در این مرحله؛ فیلد پنهان اصلاً در فرم نیست.</param>
/// <param name="CanOpenForm">کاربر مجوز خود فرم را هم دارد.</param>
public sealed record TaskDetailDto(long Id, long InstanceId, string Title, string Process, string Step, string? Help, string? Role, string? Requester, DateTime StartedAt, DateTime? DueAt, FormDefinition Form, FormValues Values, HashSet<string> Editable,
    HashSet<string> Required, List<NodeOutcome> Outcomes, bool CanAct, bool CanDelegate, string? DoneText, string Url, bool CanOpenForm, string Entity, long EntityId, InstanceMapDto Map);

/// <summary>طرح و جای کار برای نقشه، و سرگذشت.</summary>
public sealed record InstanceMapDto(ProcessDefinition Definition, FormDefinition Form, HashSet<string> Visited, HashSet<string> Active, HashSet<string> Walked, List<ProcessEventDto> Events, string? Result, ResultKind? ResultKind);

public sealed record NoticeDto(long Id, string Text, string? Url, DateTime At, bool Read);

/// <summary>کارتابل: کارهای من، درخواست‌های من، تصمیم و ارجاع. هر کاربر واردشده کارتابل خودش را دارد و مجوز جدا نمی‌خواهد.</summary>
public class ProcessTaskService(IFormsDbContext db, ProcessRuntime runtime, IRecordAccess records, IUserDirectory users, IAccessControl access, IUnitOfWork uow, TimeProvider clock)
{
    public const int Limit = 500;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private async Task<IQueryable<ProcessTask>> MineAsync(CancellationToken ct)
    {
        var (user, me) = (access.UserId, await runtime.MyEmployeesAsync(ct));
        return db.Tasks.AsNoTracking().Where(t => t.State == TaskState.Open && t.Users.Any(u => u.UserId == user || (u.EmployeeId != null && me.Contains(u.EmployeeId.Value))));
    }

    public async Task<int> OpenCountAsync(CancellationToken ct) => await (await MineAsync(ct)).CountAsync(ct);

    public async Task<InboxDto> ListAsync(InboxView view, string? term, string? process, CancellationToken ct)
    {
        term = PersianText.NormalizeOrNull(term);
        var user = access.UserId;
        List<InboxItemDto> items;
        if (view == InboxView.Mine)
        {
            var query = from i in db.Instances.AsNoTracking() join p in db.Processes on i.ProcessId equals p.Id where i.StartedBy == user select new { i, p.Title };
            if (term is not null) query = query.Where(x => x.i.Title.Contains(term));
            if (process is not null) query = query.Where(x => x.Title == process);
            var rows = await query.OrderByDescending(x => x.i.Id).Take(Limit + 1).Select(x => new
            {
                x.i.Id, x.i.Title, Process = x.Title, x.i.StartedByName, x.i.StartedAt, x.i.Status, x.i.ResultTitle, x.i.ResultKind,
                Open = x.i.Tasks.Where(t => t.State == TaskState.Open).Select(t => new { t.Title, People = t.Users.Select(u => u.Name).ToList(), t.DueAt }).ToList()
            }).ToListAsync(ct);
            items = rows.Select(x => new InboxItemDto(0, x.Id, x.Title, string.Join("، ", x.Open.Select(o => o.Title)), x.Process, x.StartedByName, x.StartedAt, x.Open.Min(o => o.DueAt), x.Open.Any(o => o.DueAt < Now),
                x.Status == InstanceStatus.Running ? null : x.ResultTitle, x.Status == InstanceStatus.Cancelled ? ResultKind.Neutral : x.ResultKind, string.Join("، ", x.Open.SelectMany(o => o.People).Distinct()), $"/processes/runs/{x.Id}")).ToList();
        }
        else
        {
            var tasks = view == InboxView.Open ? await MineAsync(ct) : db.Tasks.AsNoTracking().Where(t => t.State == TaskState.Done && t.DoneBy == user);
            var query = from t in tasks join i in db.Instances on t.InstanceId equals i.Id join p in db.Processes on i.ProcessId equals p.Id select new { t, i, p.Title };
            if (term is not null) query = query.Where(x => x.i.Title.Contains(term) || x.i.StartedByName!.Contains(term) || x.t.Title.Contains(term));
            if (process is not null) query = query.Where(x => x.Title == process);
            query = view == InboxView.Open ? query.OrderBy(x => x.t.DueAt == null).ThenBy(x => x.t.DueAt).ThenBy(x => x.t.OpenedAt) : query.OrderByDescending(x => x.t.DoneAt);
            var rows = await query.Take(Limit + 1).Select(x => new { x.t.Id, x.t.InstanceId, x.i.Title, Step = x.t.Title, Process = x.Title, x.i.StartedByName, x.t.OpenedAt, x.t.DoneAt, x.t.DueAt, x.t.OutcomeTitle }).ToListAsync(ct);
            items = rows.Select(x => new InboxItemDto(x.Id, x.InstanceId, x.Title, x.Step, x.Process, x.StartedByName, (view == InboxView.Open ? x.OpenedAt : x.DoneAt) ?? Now, x.DueAt, view == InboxView.Open && x.DueAt < Now, x.OutcomeTitle, null, null, $"/tasks/{x.Id}")).ToList();
        }
        return new InboxDto(items.Take(Limit).ToList(), items.Count > Limit, await OpenCountAsync(ct), items.Select(i => i.Process).Distinct().Order().ToList());
    }

    public async Task<TaskDetailDto> GetAsync(long taskId, CancellationToken ct)
    {
        var instanceId = await db.Tasks.Where(t => t.Id == taskId).Select(t => (long?)t.InstanceId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("این کار پیدا نشد.");
        var (run, subject) = await runtime.LoadAsync(instanceId, null, false, ct);
        var task = run.Instance.Tasks.First(t => t.Id == taskId);
        var canAct = await runtime.CanActAsync(task, ct);
        if (!canAct && task.DoneBy != access.UserId && !access.Has(FormsPermissions.Monitor) && !await runtime.IsInvolvedAsync(subject.Entity, subject.Id, ct)) throw new ForbiddenException("این کار به شما داده نشده است.");
        var node = run.Process.Find(task.NodeKey)!;
        var hidden = node.Fields.Where(f => f.Value == FieldAccess.Hidden).Select(f => f.Key).ToHashSet();
        var own = run.Process.Form.Fields.Select(f => f.Key).ToHashSet();
        var editable = ProcessRuntime.Editable(node, run.Form, run.Process.Form);
        // فیلد فرایند که هنوز خالی است و در این مرحله هم باز نیست، دیده نمی‌شود
        var form = new FormDefinition { Fields = run.Form.Fields.Where(f => !hidden.Contains(f.Key) && (!own.Contains(f.Key) || editable.Contains(f.Key) || !run.Values[f.Key].IsEmpty(f.Type)) && f.Type != FieldType.Button).ToList(), Calendar = run.Form.Calendar };
        var open = task.State == TaskState.Open && run.Instance.IsRunning;
        return new TaskDetailDto(task.Id, instanceId, run.Instance.Title, await TitleOfAsync(run.Instance.ProcessId, ct), node.Title, node.Help, task.Role, run.Instance.StartedByName, run.Instance.StartedAt, task.DueAt, form, run.Values,
            open && canAct ? editable : [], node.Fields.Where(f => f.Value == FieldAccess.Required).Select(f => f.Key).ToHashSet(), node.Outcomes, open && canAct, open && canAct && !node.NoDelegate,
            task.State == TaskState.Done ? $"{task.DoneByName}: {task.OutcomeTitle}" : open ? null : "این کار دیگر باز نیست.", subject.Url, CanOpen(subject), subject.Entity, subject.Id, await MapAsync(run, ct));
    }

    private bool CanOpen(SubjectData s) => s.Entity == SubjectReader.FormRecord || BuiltInSubject.Find(s.Entity) is { } b && access.Has(b.Permission);

    private Task<string> TitleOfAsync(int processId, CancellationToken ct) => db.Processes.Where(p => p.Id == processId).Select(p => p.Title).FirstAsync(ct);

    /// <summary>خط‌هایی که کار از آن‌ها گذشته، به شکل «از>به».</summary>
    internal static HashSet<string> WalkedOf(ProcessInstance i) => i.Tokens.Select(t => $"{t.FromKey}>{t.NodeKey}").ToHashSet();

    private async Task<InstanceMapDto> MapAsync(ProcessRun run, CancellationToken ct)
    {
        var id = run.Instance.Id;
        var events = await db.Instances.AsNoTracking().Where(i => i.Id == id).SelectMany(i => i.Events).OrderBy(e => e.Id).Select(e => new ProcessEventDto(e.At, e.Kind, e.Text, e.UserName, e.Note)).ToListAsync(ct);
        return new InstanceMapDto(run.Process, run.Form, run.Instance.Tokens.Where(t => t.Status == TokenStatus.Passed).Select(t => t.NodeKey).ToHashSet(), run.Instance.Active.Select(t => t.NodeKey).ToHashSet(), WalkedOf(run.Instance), events,
            run.Instance.ResultTitle, run.Instance.ResultKind);
    }

    /// <summary>یک اجرا برای صفحه پیگیری: فرستنده، کسانی که در آن کاری داشته‌اند و پیگیری‌کننده‌ها.</summary>
    public async Task<(ProcessStateDto State, InstanceMapDto Map, string Title, string Url, bool CanOpenForm, bool CanManage)> RunAsync(long instanceId, CancellationToken ct)
    {
        var (run, subject) = await runtime.LoadAsync(instanceId, null, false, ct);
        if (!access.Has(FormsPermissions.Monitor) && !await runtime.IsInvolvedAsync(subject.Entity, subject.Id, ct)) throw new ForbiddenException("این فرایند به شما مربوط نیست.");
        return (await StateOfAsync(run.Instance, ct), await MapAsync(run, ct), run.Instance.Title, subject.Url, CanOpen(subject), access.Has(FormsPermissions.MonitorManage));
    }

    private async Task<ProcessStateDto> StateOfAsync(ProcessInstance i, CancellationToken ct)
    {
        var tasks = new List<OpenTaskDto>();
        foreach (var t in i.Tasks.Where(t => t.State is TaskState.Open or TaskState.Waiting).OrderBy(t => t.State == TaskState.Waiting).ThenBy(t => t.OrderNo))
            tasks.Add(new OpenTaskDto(t.Id, t.Title, t.Role, t.People, t.OpenedAt, t.DueAt, t.State == TaskState.Waiting, t.State == TaskState.Open && await runtime.CanActAsync(t, ct)));
        return new ProcessStateDto(i.Id, await TitleOfAsync(i.ProcessId, ct), i.Status, i.ResultTitle, i.ResultKind, i.StartedAt, i.StartedByName, tasks, null, i.IsRunning || i.LocksRecord);
    }

    /// <summary>وضعیت فرایند برای فرمی که کاربر باز کرده؛ null = این فرم فرایندی ندارد. (خود فرم مجوزش را کنترل کرده است.)</summary>
    public async Task<ProcessStateDto?> StateAsync(string entity, long id, CancellationToken ct)
    {
        var last = await db.Instances.AsNoTracking().Include(i => i.Tasks).ThenInclude(t => t.Users).Where(i => i.EntityName == entity && i.EntityId == id).OrderByDescending(i => i.Id).FirstOrDefaultAsync(ct);
        var start = last is { Status: InstanceStatus.Running } ? null : await runtime.StartableAsync(entity, id, ct);
        if (last is null) return start is null ? null : new ProcessStateDto(null, null, null, null, null, null, null, [], start.Value.Title);
        return await StateOfAsync(last, ct) with { StartTitle = start?.Title };
    }

    /// <summary>فرستادن به فرایند؛ هر کس خود فرم را می‌بیند می‌تواند بفرستد.</summary>
    public async Task<long> StartAsync(string entity, long id, CancellationToken ct)
    {
        await records.DemandAsync(entity, id, RecordAction.View, ct);
        return await runtime.StartAsync(entity, id, ct);
    }

    /// <summary>تصمیم. خروجی: متن کوتاه برای کاربر (کار الان کجاست).</summary>
    public async Task<string> DecideAsync(long taskId, string outcome, string? note, FormValues? values, CancellationToken ct)
    {
        note = PersianText.NormalizeOrNull(note);
        if (note?.Length > 2000) throw new DomainException("توضیح حداکثر ۲۰۰۰ نویسه است.");
        var i = await runtime.DecideAsync(taskId, outcome, note, values, ct);
        if (!i.IsRunning) return $"{i.Title}: {i.ResultTitle}";
        var next = string.Join("، ", i.Tasks.Where(t => t.State == TaskState.Open).Select(t => $"{t.Title} ({t.People})"));
        return next.Length > 0 ? $"{i.Title} رفت به: {next}" : $"{i.Title}: انجام شد و فرایند ادامه دارد.";
    }

    /// <summary>دادن کار به دیگری.</summary>
    public async Task DelegateAsync(long taskId, int toUser, string? note, CancellationToken ct)
    {
        var instanceId = await db.Tasks.Where(t => t.Id == taskId).Select(t => (long?)t.InstanceId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("این کار پیدا نشد.");
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"wf:i:{instanceId}", ct);
        var (run, _) = await runtime.LoadAsync(instanceId, null, true, ct);
        var task = run.Instance.Tasks.First(t => t.Id == taskId);
        var manager = access.Has(FormsPermissions.MonitorManage);
        if (!manager && !await runtime.CanActAsync(task, ct)) throw new ForbiddenException("این کار به شما داده نشده است.");
        if (!manager && run.Process.Find(task.NodeKey)?.NoDelegate == true) throw new DomainException("این کار را نمی‌شود به دیگری داد.");
        var all = await users.UsersAsync(ct);
        var to = all.FirstOrDefault(u => u.Id == toUser) ?? throw new DomainException("کاربر انتخاب‌شده فعال نیست.");
        if (task.Users.Any(u => u.UserId == toUser)) throw new DomainException($"این کار همین الان پیش {to.Name} است.");
        var from = task.People;
        task.Reassign([new Assignee(null, to.Id, to.Name, TaskUserKind.Delegate)]);
        var me = all.FirstOrDefault(u => u.Id == access.UserId)?.Name;
        run.Instance.Log(EventKind.Moved, $"{task.Title}: از {from} به {to.Name} داده شد", Now, new Actor(access.UserId, null, me), task.NodeKey, PersianText.NormalizeOrNull(note));
        db.Add(new ProcessNotice(to.Id, run.Instance, $"{me} کار «{task.Title}» برای {run.Instance.Title} را به شما داد.", $"/tasks/{taskId}", Now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>کاربران برای ارجاع (فقط نام).</summary>
    public Task<List<AppUserRef>> UsersAsync(CancellationToken ct) => users.UsersAsync(ct);

    // ---------- اعلان ----------

    public async Task<List<NoticeDto>> NoticesAsync(CancellationToken ct)
    {
        var user = access.UserId;
        return await db.Notices.AsNoTracking().Where(n => n.UserId == user).OrderByDescending(n => n.Id).Take(200).Select(n => new NoticeDto(n.Id, n.Text, n.Url, n.CreatedAt, n.ReadAt != null)).ToListAsync(ct);
    }

    public async Task ReadAsync(long? id, CancellationToken ct)
    {
        var user = access.UserId;
        foreach (var n in await db.Notices.Where(n => n.UserId == user && n.ReadAt == null && (id == null || n.Id == id)).ToListAsync(ct)) n.Read(Now);
        await db.SaveChangesAsync(ct);
    }
}

// ---------------------------------------------------------------------- پیگیری

public sealed record MonitorRowDto(long Id, string Title, string Process, string? StartedBy, DateTime StartedAt, InstanceStatus Status, string? Result, ResultKind? ResultKind, string Step, string People, DateTime? Since, bool Late, string? Error);

/// <summary>همه کارهای در جریان، جابه‌جایی مسئول، لغو و گزارش عملکرد.</summary>
public class ProcessMonitorService(IFormsDbContext db, ProcessRuntime runtime, IAccessControl access, TimeProvider clock)
{
    public const int Limit = 1000;

    public async Task<(List<MonitorRowDto> Rows, bool More)> ListAsync(int? processId, InstanceStatus? status, bool lateOnly, string? term, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Monitor);
        var now = clock.GetUtcNow().UtcDateTime;
        var query = from i in db.Instances.AsNoTracking() join p in db.Processes on i.ProcessId equals p.Id select new { i, p.Title };
        if (processId is int pid) query = query.Where(x => x.i.ProcessId == pid);
        if (status is { } s) query = query.Where(x => x.i.Status == s);
        if (lateOnly) query = query.Where(x => x.i.Error != null || x.i.Tasks.Any(t => t.State == TaskState.Open && t.DueAt < now));
        if (PersianText.NormalizeOrNull(term) is { } q) query = query.Where(x => x.i.Title.Contains(q) || x.i.StartedByName!.Contains(q) || x.i.Tasks.Any(t => t.State == TaskState.Open && t.Users.Any(u => u.Name.Contains(q))));
        var rows = await query.OrderByDescending(x => x.i.Id).Take(Limit + 1).Select(x => new
        {
            x.i.Id, x.i.Title, Process = x.Title, x.i.StartedByName, x.i.StartedAt, x.i.Status, x.i.ResultTitle, x.i.ResultKind, x.i.Error,
            Open = x.i.Tasks.Where(t => t.State == TaskState.Open).Select(t => new { t.Title, People = t.Users.Select(u => u.Name).ToList(), t.OpenedAt, t.DueAt }).ToList()
        }).ToListAsync(ct);
        return (rows.Take(Limit).Select(x => new MonitorRowDto(x.Id, x.Title, x.Process, x.StartedByName, x.StartedAt, x.Status, x.ResultTitle, x.ResultKind, string.Join("، ", x.Open.Select(o => o.Title).Distinct()),
            string.Join("، ", x.Open.SelectMany(o => o.People).Distinct()), x.Open.Min(o => o.OpenedAt), x.Open.Any(o => o.DueAt < now), x.Error)).ToList(), rows.Count > Limit);
    }

    public async Task<List<AssigneeRef>> ProcessesAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Monitor);
        return await db.Processes.AsNoTracking().OrderBy(p => p.Title).Select(p => new AssigneeRef(p.Id, p.Title)).ToListAsync(ct);
    }

    public Task CancelAsync(long id, string? note, CancellationToken ct)
    {
        access.Demand(FormsPermissions.MonitorManage);
        return runtime.CancelAsync(id, PersianText.NormalizeOrNull(note), ct);
    }

    /// <summary>باز کردن قفل رکوردی که از فرایند گذشته، برای اصلاح.</summary>
    public async Task UnlockAsync(long id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.MonitorManage);
        var i = await db.Instances.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("فرایند پیدا نشد.");
        i.Unlock();
        i.Log(EventKind.Note, "قفل فرم باز شد", clock.GetUtcNow().UtcDateTime, new Actor(access.UserId, null, null));
        await db.SaveChangesAsync(ct);
    }

    public static readonly (string Key, string Title, string Description)[] Reports =
    [
        ("steps", "زمان مرحله‌ها", "هر مرحله چند بار انجام شده، به‌طور متوسط چند ساعت طول کشیده و چند بار از مهلت گذشته؛ گلوگاه‌ها بالا می‌آیند."),
        ("people", "کار افراد", "کارهای انجام‌شده و باز هر نفر با میانگین زمان پاسخ."),
        ("results", "نتیجه فرایندها", "تعداد تأیید، رد و لغو هر فرایند و میانگین زمان از شروع تا پایان."),
    ];

    public async Task<ReportTable> ReportAsync(string type, string? from, string? to, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Monitor);
        var start = PersianDate.TryParse(from, out var f) ? PersianDate.IranDayStartUtc(f) : DateTime.MinValue.AddYears(1900);
        var end = PersianDate.TryParse(to, out var t) ? PersianDate.IranDayStartUtc(t.AddDays(1)) : DateTime.MaxValue.AddYears(-10);
        List<string> filters = from is null && to is null ? [] : [$"از {from ?? "ابتدا"} تا {to ?? "امروز"}"];
        static decimal Hours(IEnumerable<(DateTime From, DateTime To)> spans) => Math.Round(spans.Select(s => (decimal)(s.To - s.From).TotalHours).DefaultIfEmpty(0).Average(), 1);
        static ReportColumn Number(string key, string title, bool sum = true) => new(key, title, ReportColumnKind.Number, Sum: sum);
        ReportTable Table(string title, List<ReportColumn> columns, IEnumerable<object?[]> rows) =>
            new(title, filters, columns, rows.Select(r => new ReportRow(columns.Select((c, i) => (c.Key, Value: r[i] is int n ? (decimal)n : r[i])).ToDictionary(x => x.Key, x => x.Value))).ToList());

        if (type == "results")
        {
            var runs = await (from i in db.Instances.AsNoTracking() join p in db.Processes on i.ProcessId equals p.Id where i.StartedAt >= start && i.StartedAt < end select new { p.Title, i.Status, i.ResultKind, i.StartedAt, i.EndedAt }).ToListAsync(ct);
            return Table("نتیجه فرایندها", [new("process", "فرایند"), Number("all", "همه"), Number("running", "در جریان"), Number("approved", "تأیید"), Number("rejected", "رد"), Number("cancelled", "لغو"), Number("other", "نتیجه دیگر"), Number("hours", "میانگین ساعت تا پایان", false)],
                runs.GroupBy(r => r.Title).OrderByDescending(g => g.Count()).Select(g => (object?[])[g.Key, g.Count(), g.Count(r => r.Status == InstanceStatus.Running), g.Count(r => r.ResultKind == ResultKind.Approved), g.Count(r => r.ResultKind == ResultKind.Rejected),
                    g.Count(r => r.Status == InstanceStatus.Cancelled), g.Count(r => r.Status == InstanceStatus.Completed && r.ResultKind == ResultKind.Neutral), Hours(g.Where(r => r.EndedAt is not null).Select(r => (r.StartedAt, r.EndedAt!.Value)))]));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var tasks = await (from x in db.Tasks.AsNoTracking() join i in db.Instances on x.InstanceId equals i.Id join p in db.Processes on i.ProcessId equals p.Id
                           where x.OpenedAt >= start && x.OpenedAt < end && (x.State == TaskState.Open || x.State == TaskState.Done)
                           select new { Process = p.Title, x.Title, x.State, x.OpenedAt, x.DoneAt, x.DueAt, x.DoneByName, People = x.Users.Select(u => u.Name).ToList() }).ToListAsync(ct);
        var done = tasks.Where(x => x is { State: TaskState.Done, DoneAt: not null }).ToList();
        if (type == "people")
        {
            var names = done.Select(x => x.DoneByName ?? "برنامه").Concat(tasks.Where(x => x.State == TaskState.Open).SelectMany(x => x.People)).Distinct();
            return Table("کار افراد", [new("name", "نام"), Number("done", "انجام‌شده"), Number("hours", "میانگین ساعت پاسخ", false), Number("late", "بعد از مهلت"), Number("open", "کار باز"), Number("overdue", "باز و مهلت‌گذشته")],
                names.Select(n =>
                {
                    var mine = done.Where(x => (x.DoneByName ?? "برنامه") == n).ToList();
                    var open = tasks.Where(x => x.State == TaskState.Open && x.People.Contains(n)).ToList();
                    return (Count: mine.Count, Row: (object?[])[n, mine.Count, Hours(mine.Select(x => (x.OpenedAt!.Value, x.DoneAt!.Value))), mine.Count(x => x.DueAt < x.DoneAt), open.Count, open.Count(x => x.DueAt < now)]);
                }).OrderByDescending(x => x.Count).Select(x => x.Row));
        }
        return Table("زمان مرحله‌ها", [new("process", "فرایند"), new("step", "مرحله"), Number("done", "انجام‌شده"), Number("hours", "میانگین ساعت", false), Number("max", "بیشترین ساعت", false), Number("late", "بعد از مهلت"), Number("open", "باز")],
            tasks.GroupBy(x => (x.Process, x.Title)).Select(g =>
            {
                var spans = g.Where(x => x is { State: TaskState.Done, DoneAt: not null }).Select(x => (From: x.OpenedAt!.Value, To: x.DoneAt!.Value)).ToList();
                var average = Hours(spans);
                return (average, Row: (object?[])[g.Key.Process, g.Key.Title, spans.Count, average, spans.Count == 0 ? 0 : Math.Round((decimal)spans.Max(x => (x.To - x.From).TotalHours), 1), g.Count(x => x.DueAt < (x.DoneAt ?? now)), g.Count(x => x.State == TaskState.Open)]);
            }).OrderByDescending(x => x.average).Select(x => x.Row));
    }
}

/// <summary>زنگ یادآوری: کارهای کارتابل و اعلان‌های خوانده‌نشده.</summary>
public class ProcessReminders(IFormsDbContext db, ProcessTaskService tasks, IAccessControl access, TimeProvider clock) : IReminderSource
{
    public IEnumerable<ReminderKind> Kinds => [new("wf.tasks", "کارهای کارتابل"), new("wf.notices", "اعلان فرایندها")];

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        var list = new List<Reminder>();
        var inbox = await tasks.ListAsync(InboxView.Open, null, null, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (inbox.Items.Count(i => i.DueAt < now) is > 0 and var late) list.Add(new Reminder("wf.tasks", $"{late} کار کارتابل از مهلتش گذشته است.", "/tasks", true));
        if (inbox.OpenCount > 0) list.Add(new Reminder("wf.tasks", inbox.OpenCount == 1 ? $"یک کار در کارتابل: {inbox.Items[0].Step}، {inbox.Items[0].Title}" : $"{inbox.OpenCount} کار در کارتابل شماست؛ تازه‌ترین: {inbox.Items.MaxBy(i => i.At)!.Title}", inbox.OpenCount == 1 ? inbox.Items[0].Url : "/tasks"));
        var user = access.UserId;
        foreach (var n in await db.Notices.AsNoTracking().Where(n => n.UserId == user && n.ReadAt == null).OrderByDescending(n => n.Id).Take(5).ToListAsync(ct)) list.Add(new Reminder("wf.notices", n.Text, "/tasks?view=notices"));
        return list;
    }
}

// ---------------------------------------------------------------------- وب‌سرویس

public sealed record ConnectionDto(int Id, string Code, string Title, string BaseUrl, string? HeaderName, bool HasSecret, bool IsActive);

/// <param name="Secret">null = دست نزن؛ خالی = پاک شود.</param>
public sealed record SaveConnectionRequest(string Title, string BaseUrl, string? HeaderName, string? Secret, bool IsActive = true);

/// <summary>وب‌سرویس‌های بیرونی که کارها صدا می‌زنند. کلید محرمانه رمزشده نگه داشته می‌شود و دیگر نشان داده نمی‌شود.</summary>
public class ConnectionService(IFormsDbContext db, IHttpCaller http, IAccessControl access)
{
    /// <summary>فهرست (نام و کد برای طراح هم لازم است؛ آدرس و سربرگ فقط برای مدیر وب‌سرویس).</summary>
    public async Task<List<ConnectionDto>> ListAsync(CancellationToken ct)
    {
        access.DemandAny(FormsPermissions.Connection, FormsPermissions.Design, FormsPermissions.Process);
        var full = access.Has(FormsPermissions.Connection);
        return (await db.Connections.AsNoTracking().OrderBy(c => c.Title).ToListAsync(ct)).Select(c => new ConnectionDto(c.Id, c.Code, c.Title, full ? c.BaseUrl : "", full ? c.HeaderName : null, c.SecretData is not null, c.IsActive)).ToList();
    }

    public async Task SaveAsync(int? id, SaveConnectionRequest r, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Connection);
        FormConnection c;
        if (id is int existing) c = await db.Connections.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("وب‌سرویس پیدا نشد.");
        else db.Add(c = new FormConnection("c" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray())[..8]));
        // آدرس که عوض شد کلید قبلی به مقصد تازه فرستاده نمی‌شود مگر دوباره وارد شود
        var moved = c.Id > 0 && Uri.TryCreate(r.BaseUrl?.Trim(), UriKind.Absolute, out var next) && Uri.TryCreate(c.BaseUrl, UriKind.Absolute, out var old) && next.Authority != old.Authority;
        if (moved && r.Secret is null && c.SecretData is not null) throw new DomainException("آدرس وب‌سرویس عوض شده است؛ کلید محرمانه را دوباره وارد کنید.");
        c.Update(r.Title, r.BaseUrl!, r.HeaderName, r.Secret is null ? null : r.Secret.Length == 0 ? "" : http.Protect(r.Secret), r.IsActive);
        if (await db.Connections.AnyAsync(x => x.Id != c.Id && x.Title == c.Title, ct)) throw new DomainException($"وب‌سرویس «{c.Title}» قبلاً تعریف شده است.");
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Connection);
        var c = await db.Connections.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("وب‌سرویس پیدا نشد.");
        var key = $"\"{c.Code}\"";
        if (await db.Versions.AnyAsync(v => v.DefinitionJson.Contains(key), ct) || await db.ProcessVersions.AnyAsync(v => v.DefinitionJson.Contains(key), ct)) throw new DomainException($"«{c.Title}» در فرم یا فرایندی به کار رفته و حذف نمی‌شود؛ غیرفعالش کنید.");
        db.Remove(c);
        await db.SaveChangesAsync(ct);
    }
}
