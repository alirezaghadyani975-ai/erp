using Erp.Forms.Domain;
using Erp.Personnel.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

/// <summary>تبدیل «چه کسی» به آدم‌های واقعی: چارت سازمانی، کاربران و نقش‌های برنامه، یا فیلد فرم.</summary>
public class AssigneeResolver(IOrgDirectory org, IUserDirectory users)
{
    private static Assignee Of(OrgMemberRef m) => new(m.EmployeeId, m.UserId, m.Name, m.Kind switch { 2 => TaskUserKind.Acting, 3 => TaskUserKind.Substitute, _ => TaskUserKind.Owner });

    private static AssigneeSlot Slot(OrgPostRef p) => new(p.Title, p.Members.Select(Of).ToList());

    /// <param name="requester">کارمند درخواست‌کننده؛ null = پرونده کارمندی ندارد.</param>
    /// <param name="starter">کاربری که فرستاده.</param>
    /// <param name="actor">پیدا کردن انجام‌دهنده یک مرحله با کلیدش.</param>
    public async Task<List<AssigneeSlot>> ResolveAsync(AssigneeRule rule, FormScope scope, int? requester, Assignee? starter, Func<string, Assignee?> actor, DateOnly today, CancellationToken ct)
    {
        async Task<List<AssigneeSlot>> Employees(IReadOnlyCollection<int> ids) =>
            (await org.PresentAsync(ids, today, ct)).Select(m => new AssigneeSlot(null, [Of(m)])).ToList();

        switch (rule.Kind)
        {
            case AssigneeKind.Manager when requester is int r:
                var path = await org.ManagersAsync(r, today, ct);
                return path.Count == 0 ? [] : [Slot(path[Math.Clamp((rule.Levels ?? 1) - 1, 0, path.Count - 1)])];
            case AssigneeKind.ManagerChain when requester is int r:
                var chain = await org.ManagersAsync(r, today, ct);
                if (rule.UntilRank is { } rank)
                {
                    // رده مقصد هم تأیید می‌کند؛ اگر در مسیر نیست تا اولین رده بالاتر از آن
                    var order = await org.RankOrderAsync((int)rank.Id, ct);
                    var at = chain.FindIndex(p => p.RankId == rank.Id);
                    if (at < 0) at = chain.FindIndex(p => p.RankOrder < order);
                    if (at >= 0) chain = chain[..(at + 1)];
                }
                if (rule.Levels is int n && n > 0) chain = chain[..Math.Min(n, chain.Count)];
                return chain.Select(Slot).ToList();
            case AssigneeKind.Position:
                var posts = new List<AssigneeSlot>();
                foreach (var p in rule.Refs) if (await org.PositionAsync((int)p.Id, requester, today, ct) is { } post) posts.Add(Slot(post));
                return posts;
            case AssigneeKind.UnitHead:
                var units = rule.Field is not null ? scope.Value(rule.Field)?.RefId is long u ? [(int)u] : new List<int>() : rule.Refs.Select(x => (int)x.Id).ToList();
                var heads = new List<AssigneeSlot>();
                foreach (var unit in units) if (await org.UnitHeadAsync(unit, requester, today, ct) is { } head) heads.Add(Slot(head));
                return heads;
            case AssigneeKind.Employee: return await Employees(rule.Refs.Select(x => (int)x.Id).ToList());
            case AssigneeKind.Field: return scope.Value(rule.Field)?.RefId is long e ? await Employees([(int)e]) : [];
            case AssigneeKind.User:
                var names = (await users.UsersAsync(ct)).ToDictionary(x => x.Id);
                return rule.Refs.Where(x => names.ContainsKey((int)x.Id)).Select(x => new AssigneeSlot(null, [new Assignee(null, (int)x.Id, names[(int)x.Id].Name)])).ToList();
            case AssigneeKind.Role:
                // هر کاربرِ نقش یک کار جدا نیست؛ حالت «همه» یا «بیش از نصف» از روی همین فهرست حساب می‌شود
                return (await users.InRolesAsync(rule.Refs.Select(x => (int)x.Id).ToList(), ct)).Select(x => new AssigneeSlot(string.Join("، ", rule.Refs.Select(y => y.Title)), [new Assignee(null, x.Id, x.Name)])).ToList();
            case AssigneeKind.Requester:
                return requester is int me && (await org.PresentAsync([me], today, ct)).FirstOrDefault() is { UserId: not null } m ? [new AssigneeSlot("درخواست‌کننده", [Of(m)])] : starter is null ? [] : [new AssigneeSlot("درخواست‌کننده", [starter])];
            case AssigneeKind.Actor: return actor(rule.Field ?? "") is { } done ? [new AssigneeSlot(null, [done])] : [];
            default: return [];
        }
    }

    public Task<(int Id, string Name)?> EmployeeAsync(int userId, CancellationToken ct) => org.EmployeeOfAsync(userId, ct);

    public async Task<int?> EmployeeOfAsync(int userId, CancellationToken ct) => (await org.EmployeeOfAsync(userId, ct))?.Id;

    /// <summary>کارمندِ کاربر و غایبانی که امروز جانشینشان است.</summary>
    public async Task<List<int>> EmployeesOfUserAsync(int userId, DateOnly today, CancellationToken ct) =>
        await org.EmployeeOfAsync(userId, ct) is { } e ? [e.Id, .. await org.StandsInForAsync(e.Id, today, ct)] : [];

    public async Task<List<Assignee>> ManagersAsync(int employeeId, DateOnly today, CancellationToken ct) =>
        (await org.ManagersAsync(employeeId, today, ct)).FirstOrDefault()?.Members.Select(Of).ToList() ?? [];
}

/// <summary>ثبت اعلان برای کاربران؛ کارمند بی‌کاربر اعلان نمی‌گیرد.</summary>
public class ProcessNotifier(IFormsDbContext db, AssigneeResolver resolver, IAccessControl access, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>کار «اعلان به افراد» از دکمه یا مرحله خودکار.</summary>
    internal async Task SendAsync(AssigneeRule to, string text, ActionContext c, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(PersianDate.ToIranTime(Now));
        var scope = new FormScope(c.Definition, c.Values, Extra: c.Extra);
        var starter = new Assignee(null, c.Run?.Instance.StartedBy ?? access.UserId, c.Run?.Instance.StartedByName ?? "");
        var requester = c.Run?.Instance.RequesterId ?? await resolver.EmployeeOfAsync(access.UserId, ct);
        var slots = await resolver.ResolveAsync(to, scope, requester, starter, key => c.Run is null ? null : ProcessRuntime.ActorOf(c.Run, key), today, ct);
        Add(slots.SelectMany(s => s.People), text, c.Run?.Instance, c.Extra.GetValueOrDefault("URL"));
    }

    internal void Add(IEnumerable<Assignee> people, string text, ProcessInstance? instance, string? url)
    {
        foreach (var user in people.Select(p => p.UserId).OfType<int>().Distinct()) db.Add(new ProcessNotice(user, instance, text, url, Now));
    }
}

/// <summary>
/// اجرای فرایندها: شروع، تصمیم، پایان و کار زمان‌بندی‌شده؛ همه در یک تراکنش با خود رکورد. مرحله‌ها را <see cref="ProcessEngine"/> می‌برد و
/// اینجا داده را می‌خواند، می‌نویسد و قفل رکورد را نگه می‌دارد.
/// </summary>
public class ProcessRuntime(IFormsDbContext db, SubjectReader subjects, AssigneeResolver resolver, ProcessNotifier notifier, ActionRunner actions, IServiceProvider services, IUserDirectory users,
    IAccessControl access, IUnitOfWork uow, TimeProvider clock) : IProcessHost
{
    public DateTime NowUtc => clock.GetUtcNow().UtcDateTime;
    public DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(NowUtc));

    // ---------- پرسش درباره یک رکورد ----------

    /// <summary>چرا این رکورد الان اصلاح و حذف نمی‌شود؛ null = آزاد.</summary>
    public async Task<string?> LockReasonAsync(string entity, long id, CancellationToken ct)
    {
        var last = await db.Instances.AsNoTracking().Where(i => i.EntityName == entity && i.EntityId == id && (i.Status == InstanceStatus.Running || i.LocksRecord))
            .OrderByDescending(i => i.Id).Select(i => new { i.Status, i.ResultTitle }).FirstOrDefaultAsync(ct);
        return last is null ? null : last.Status == InstanceStatus.Running ? "در فرایند است و تا پایانش از کارتابل اصلاح می‌شود؛ اگر اشتباه فرستاده شده، مسئول فرایند لغوش کند."
            : $"با نتیجه «{last.ResultTitle}» از فرایند گذشته و قفل است.";
    }

    /// <summary>کاربر جاری در فرایند این رکورد کاری داشته یا خودش آن را فرستاده است.</summary>
    public async Task<bool> IsInvolvedAsync(string entity, long id, CancellationToken ct)
    {
        var user = access.UserId;
        if (await db.Instances.AnyAsync(i => i.EntityName == entity && i.EntityId == id && (i.StartedBy == user || i.Tasks.Any(t => t.DoneBy == user || t.Users.Any(u => u.UserId == user))), ct)) return true;
        var me = await MyEmployeesAsync(ct);
        return me.Count > 0 && await db.Instances.AnyAsync(i => i.EntityName == entity && i.EntityId == id && i.Tasks.Any(t => t.Users.Any(u => u.EmployeeId != null && me.Contains(u.EmployeeId.Value))), ct);
    }

    private List<int>? _mine;

    /// <summary>کارمندِ کاربر جاری و کسانی که امروز جانشینشان است؛ کار همه این‌ها کار اوست.</summary>
    public async Task<List<int>> MyEmployeesAsync(CancellationToken ct) => _mine ??= await resolver.EmployeesOfUserAsync(access.UserId, Today, ct);

    public async Task<bool> CanActAsync(ProcessTask task, CancellationToken ct)
    {
        var user = access.UserId;
        if (task.Users.Any(u => u.UserId == user)) return true;
        var me = await MyEmployeesAsync(ct);
        return task.Users.Any(u => u.EmployeeId is int e && me.Contains(e));
    }

    private Actor? _actor;

    private async Task<Actor> ActorAsync(CancellationToken ct)
    {
        if (_actor is not null) return _actor;
        var user = access.UserId;
        var employee = await resolver.EmployeeAsync(user, ct);
        var name = employee?.Name ?? (await users.UsersAsync(ct)).FirstOrDefault(u => u.Id == user)?.Name;
        return _actor = new Actor(user, employee?.Id, name);
    }

    // ---------- شروع ----------

    /// <summary>فرایندی که برای این رکورد می‌شود شروع کرد: فعال، و شرط شروعش درست.</summary>
    private async Task<(BusinessProcess Process, ProcessDefinition Definition)?> FindAsync(SubjectData subject, string key, StartMode? mode, CancellationToken ct)
    {
        foreach (var p in await db.Processes.AsNoTracking().Include(p => p.Versions).Where(p => p.Subject == key && p.IsActive && p.CurrentVersion != null).OrderBy(p => p.Id).ToListAsync(ct))
        {
            var def = ProcessDefinition.Parse(p.Published!.DefinitionJson);
            if (mode is not null && def.Start != mode) continue;
            if (def.StartWhen is null || def.StartWhen.IsTrue(new FormScope(def.Merge(subject.Definition), subject.Values), Today)) return (p, def);
        }
        return null;
    }

    /// <summary>دکمه شروع برای این رکورد؛ null = فرایندی ندارد، در جریان است یا قبلاً تأیید شده.</summary>
    public async Task<(int ProcessId, string Title)?> StartableAsync(string entity, long id, CancellationToken ct)
    {
        if (await subjects.SubjectOfAsync(entity, id, ct) is not { } key || !await db.Processes.AnyAsync(p => p.Subject == key && p.IsActive && p.CurrentVersion != null, ct)) return null;
        if (await db.Instances.AnyAsync(i => i.EntityName == entity && i.EntityId == id && (i.Status == InstanceStatus.Running || i.LocksRecord || i.ResultKind == ResultKind.Approved), ct)) return null;
        if (await subjects.LoadAsync(entity, id, ct) is not { } subject || await FindAsync(subject, key, null, ct) is not { } found) return null;
        return (found.Process.Id, found.Definition.StartTitle ?? "ارسال به فرایند");
    }

    /// <summary>شروع با دکمه؛ دسترسی به خود رکورد را صداکننده کنترل کرده است.</summary>
    public async Task<long> StartAsync(string entity, long id, CancellationToken ct)
    {
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"wf:{entity}:{id}", ct);
        if (await db.Instances.AnyAsync(i => i.EntityName == entity && i.EntityId == id && i.Status == InstanceStatus.Running, ct)) throw new DomainException("این فرم همین الان در فرایند است.");
        var subject = await subjects.LoadAsync(entity, id, ct) ?? throw new NotFoundException("فرم پیدا نشد.");
        var key = (await subjects.SubjectOfAsync(entity, id, ct))!;
        var (process, definition) = await FindAsync(subject, key, null, ct) ?? throw new DomainException("برای این فرم فرایند فعالی نیست که شرط شروعش درست باشد.");
        var instance = await BeginAsync(process, definition, subject, null, ct);
        await tx.CommitAsync(ct);
        return instance.Id;
    }

    /// <summary>بعد از ثبت رکورد تازه، در همان تراکنش: اگر فرایندی «همین که ثبت شد» دارد یا کار فرم خواسته، شروع می‌شود.</summary>
    /// <param name="requested">دکمه یا کار «فرستادن به فرایند».</param>
    public async Task OnCreatedAsync(string entity, long id, bool requested, CancellationToken ct)
    {
        if (await subjects.SubjectOfAsync(entity, id, ct) is not { } key || !await db.Processes.AnyAsync(p => p.Subject == key && p.IsActive && p.CurrentVersion != null, ct)) return;
        // فرم زیرمجموعه را خود مرحله شروع می‌کند تا بداند منتظر کدام است
        if (_childPending) return;
        var subject = (await subjects.LoadAsync(entity, id, ct))!;
        if (await FindAsync(subject, key, requested ? null : StartMode.OnCreate, ct) is not { } found) return;
        await BeginAsync(found.Process, found.Definition, subject, null, ct);
    }

    public async Task OnDeletedAsync(string entity, long id, CancellationToken ct)
    {
        foreach (var i in await db.Instances.Where(i => i.EntityName == entity && i.EntityId == id).ToListAsync(ct)) db.Remove(i);
    }

    private bool _childPending;

    private async Task<ProcessInstance> BeginAsync(BusinessProcess process, ProcessDefinition definition, SubjectData subject, ProcessToken? parent, CancellationToken ct, Actor? actor = null)
    {
        actor ??= await ActorAsync(ct);
        var requester = await RequesterAsync(subject, ct);
        if (parent is { Id: 0 }) await db.SaveChangesAsync(ct);
        if (parent is not null) _starting.Add(parent.Id);
        var instance = new ProcessInstance(process.Id, process.CurrentVersion!.Value, subject.Entity, subject.Id, subject.Title, actor, requester, parent?.Id, NowUtc);
        db.Add(instance);
        var run = Run(instance, definition, subject, null, actor);
        await new ProcessEngine(this).StartAsync(run, ct);
        await PersistAsync(run, subject, ct);
        if (parent is not null) _starting.Remove(parent.Id);
        return instance;
    }

    /// <summary>درخواست‌کننده: فیلد کارمندی که «خود کاربر» پرش کرده (شاید به‌جای دیگری ثبت شده)، وگرنه کارمندِ ثبت‌کننده.</summary>
    private async Task<int?> RequesterAsync(SubjectData subject, CancellationToken ct) =>
        subject.Definition.Fields.Where(f => f.Type == FieldType.Employee && f.Default == "me").Select(f => subject.Values[f.Key].RefId).FirstOrDefault(r => r is not null) is long e
            ? (int)e : await resolver.EmployeeOfAsync(subject.CreatedBy, ct);

    // ---------- خواندن و نوشتن ----------

    private ProcessRun Run(ProcessInstance instance, ProcessDefinition definition, SubjectData subject, string? data, Actor actor)
    {
        definition.Form.Calendar = subject.Definition.Calendar;
        var values = subject.Values.Copy();
        if (data is not null) foreach (var (key, v) in FormJson.Read<FormValues>(data).Fields) values[key].Take(v);
        foreach (var f in definition.Form.Fields.Where(f => data is null && f.Default is not null))
        {
            var v = FormText.Parse(f.Type, f.Default == "today" ? PersianDate.ToPersian(Today) : f.Default);
            if (f.Default != "me") values[f.Key].Take(v);
        }
        var extra = subject.Extra(actor.Name, instance.StartedByName, Today);
        extra["URL"] = subject.Url;
        return new ProcessRun(instance, definition, definition.Merge(subject.Definition), values, actor) { Extra = extra };
    }

    internal async Task<(ProcessRun Run, SubjectData Subject)> LoadAsync(long instanceId, Actor? actor, bool track, CancellationToken ct)
    {
        var query = db.Instances.Include(i => i.Tokens.OrderBy(t => t.Id)).Include(i => i.Tasks.OrderBy(t => t.Id)).ThenInclude(t => t.Users).AsQueryable();
        if (!track) query = query.AsNoTrackingWithIdentityResolution();
        var instance = await query.FirstOrDefaultAsync(i => i.Id == instanceId, ct) ?? throw new NotFoundException("فرایند پیدا نشد.");
        var definition = ProcessDefinition.Parse(await db.ProcessVersions.AsNoTracking().Where(v => v.ProcessId == instance.ProcessId && v.VersionNo == instance.VersionNo).Select(v => v.DefinitionJson).FirstAsync(ct));
        var subject = await subjects.LoadAsync(instance.EntityName, instance.EntityId, ct) ?? throw new DomainException($"«{instance.Title}» دیگر وجود ندارد؛ این فرایند را لغو کنید.");
        return (Run(instance, definition, subject, instance.DataJson, actor ?? Actor.System), subject);
    }

    /// <summary>داده فرایند در خودش و تغییر فیلدهای فرم در خود رکورد می‌نشیند.</summary>
    private async Task PersistAsync(ProcessRun run, SubjectData subject, CancellationToken ct)
    {
        var own = run.Process.Form.Fields.Select(f => f.Key).ToHashSet();
        var data = new FormValues { Fields = run.Values.Fields.Where(f => own.Contains(f.Key) && !f.Value.IsEmpty(run.Process.Form.Find(f.Key)!.Type)).ToDictionary(f => f.Key, f => f.Value) };
        run.Instance.SetData(data.Fields.Count == 0 ? null : FormJson.Write(data));
        run.Instance.SetError(null);
        await db.SaveChangesAsync(ct);
        if (subject.Entity == SubjectReader.FormRecord && Changed(subject, run.Values))
            await services.GetRequired<FormRecordService>().PatchAsync(subject.Id, t => t.Values.Take(Only(subject.Definition, run.Values)), ct, fromProcess: true);
    }

    private static FormValues Only(FormDefinition def, FormValues values)
    {
        var keys = def.Fields.Select(f => f.Key).ToHashSet();
        var copy = values.Copy();
        return new FormValues { Fields = copy.Fields.Where(f => keys.Contains(f.Key)).ToDictionary(), Tables = copy.Tables.Where(t => keys.Contains(t.Key)).ToDictionary() };
    }

    private static bool Changed(SubjectData subject, FormValues values) => subject.Definition.Fields.Where(f => f.Type.IsInput()).Any(f =>
        f.IsTable
            ? values.Rows(f.Key).Count != subject.Values.Rows(f.Key).Count || values.Rows(f.Key).Zip(subject.Values.Rows(f.Key)).Any(p => f.Columns.Where(c => c.Type.IsInput()).Any(c => !p.First[c.Key].Same(p.Second[c.Key]) && !(p.First[c.Key].IsEmpty(c.Type) && p.Second[c.Key].IsEmpty(c.Type))))
            : !values[f.Key].Same(subject.Values[f.Key]) && !(values[f.Key].IsEmpty(f.Type) && subject.Values[f.Key].IsEmpty(f.Type)));

    // ---------- تصمیم ----------

    /// <summary>انجام یک کار از کارتابل. فقط فیلدهایی که این مرحله باز کرده از مقدارهای فرستاده‌شده برداشته می‌شوند.</summary>
    internal async Task<ProcessInstance> DecideAsync(long taskId, string outcome, string? note, FormValues? edited, CancellationToken ct)
    {
        var instanceId = await db.Tasks.Where(t => t.Id == taskId).Select(t => (long?)t.InstanceId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("این کار پیدا نشد.");
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"wf:i:{instanceId}", ct);
        var (run, subject) = await LoadAsync(instanceId, await ActorAsync(ct), true, ct);
        var task = run.Instance.Tasks.First(t => t.Id == taskId);
        if (!await CanActAsync(task, ct)) throw new ForbiddenException("این کار به شما داده نشده است.");
        var node = run.Process.Find(task.NodeKey)!;
        if (edited is not null) ApplyEdits(run, node, subject, edited);
        if (node.Outcomes.FirstOrDefault(o => o.Key == outcome)?.Style is OutcomeStyle.Approve or OutcomeStyle.Other) CheckRequired(run, node);
        await new ProcessEngine(this).DecideAsync(run, task, outcome, note, ct);
        await PersistAsync(run, subject, ct);
        await tx.CommitAsync(ct);
        return run.Instance;
    }

    /// <summary>فیلدهایی که در این مرحله قابل ویرایش‌اند.</summary>
    internal static HashSet<string> Editable(ProcessNode node, FormDefinition form, FormDefinition process)
    {
        var keys = node.Fields.Where(f => f.Value is FieldAccess.Edit or FieldAccess.Required).Select(f => f.Key).ToHashSet();
        if (node.EditAll) keys.UnionWith(form.Fields.Where(f => f.Type != FieldType.Computed && process.Fields.All(p => p.Key != f.Key)).Select(f => f.Key));
        return keys;
    }

    private static void ApplyEdits(ProcessRun run, ProcessNode node, SubjectData subject, FormValues edited)
    {
        foreach (var key in Editable(node, run.Form, run.Process.Form))
        {
            var f = run.Form.Fields.FirstOrDefault(x => x.Key == key);
            if (f is null || (subject.Entity != SubjectReader.FormRecord && run.Process.Form.Fields.All(p => p.Key != key))) continue;
            if (f.IsTable) run.Values.Tables[key] = edited.Copy().Rows(key);
            else run.Values[key].Take(edited[key]);
        }
        run.Values = FormEngine.Clean(run.Form, run.Values);
    }

    private static void CheckRequired(ProcessRun run, ProcessNode node)
    {
        foreach (var key in node.Fields.Where(f => f.Value == FieldAccess.Required).Select(f => f.Key))
            if (run.Form.Fields.FirstOrDefault(f => f.Key == key) is { } f && FormEngine.IsVisible(f, run.Values) && (f.IsTable ? run.Values.Rows(key).Count == 0 : run.Values[key].IsEmpty(f.Type) && f.Type != FieldType.YesNo))
                throw new DomainException($"«{f.Title}» در این مرحله الزامی است.");
        var errors = FormEngine.Check(run.Process.Form, FormEngine.Clean(run.Process.Form, run.Values)).ToList();
        // فیلد اجباری فرایند فقط در مرحله‌ای که باز است خواسته می‌شود؛ بازه و گزینه همیشه
        errors.RemoveAll(e => e.EndsWith("الزامی است.", StringComparison.Ordinal));
        if (errors.Count > 0) throw new DomainException(string.Join("\n", errors));
    }

    internal static Assignee? ActorOf(ProcessRun run, string node)
    {
        var t = run.Instance.Tasks.Where(t => t.NodeKey == node && t.State == TaskState.Done && t.DoneBy is not null).MaxBy(t => t.DoneAt);
        return t is null ? null : new Assignee(t.Users.FirstOrDefault(u => u.UserId == t.DoneBy)?.EmployeeId, t.DoneBy, t.DoneByName ?? "");
    }

    internal async Task CancelAsync(long instanceId, string? note, CancellationToken ct)
    {
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"wf:i:{instanceId}", ct);
        var instance = await db.Instances.Include(i => i.Tokens).Include(i => i.Tasks).ThenInclude(t => t.Users).FirstOrDefaultAsync(i => i.Id == instanceId, ct) ?? throw new NotFoundException("فرایند پیدا نشد.");
        // حتی اگر خود رکورد حذف شده باشد، لغو کار می‌کند
        var run = new ProcessRun(instance, new ProcessDefinition(), new FormDefinition(), new FormValues(), await ActorAsync(ct));
        await new ProcessEngine(this).CancelAsync(run, note, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ---------- کار زمان‌بندی‌شده ----------

    /// <summary>فرایندهایی که انتظار یا مهلتشان رسیده است.</summary>
    public async Task<List<long>> DueAsync(CancellationToken ct)
    {
        var now = NowUtc;
        return await db.Instances.Where(i => i.Status == InstanceStatus.Running
                && (i.Tokens.Any(t => t.Status == TokenStatus.Active && t.DueAt <= now) || i.Tasks.Any(t => t.State == TaskState.Open && t.LateAt == null && t.DueAt < now)))
            .OrderBy(i => i.Id).Select(i => i.Id).Take(200).ToListAsync(ct);
    }

    public async Task TickAsync(long instanceId, CancellationToken ct)
    {
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"wf:i:{instanceId}", ct);
        var (run, subject) = await LoadAsync(instanceId, Actor.System, true, ct);
        if (!run.Instance.IsRunning) return;
        await new ProcessEngine(this).TickAsync(run, ct);
        await PersistAsync(run, subject, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>خطای کار زمان‌بندی‌شده روی خود فرایند نوشته می‌شود تا در پیگیری دیده شود (در scope تازه صدا زده شود).</summary>
    public async Task RecordErrorAsync(long instanceId, string message, CancellationToken ct)
    {
        if (await db.Instances.FirstOrDefaultAsync(i => i.Id == instanceId, ct) is not { } i || i.Error == message) return;
        i.SetError(message);
        await db.SaveChangesAsync(ct);
    }

    // ---------- IProcessHost ----------

    public Task<List<AssigneeSlot>> ResolveAsync(AssigneeRule rule, ProcessRun run, CancellationToken ct) =>
        resolver.ResolveAsync(rule, run.Scope, run.Instance.RequesterId, run.Instance.StartedBy > 0 ? new Assignee(null, run.Instance.StartedBy, run.Instance.StartedByName ?? "") : null, key => ActorOf(run, key), Today, ct);

    public async Task<List<Assignee>> ManagersOfAsync(IReadOnlyCollection<ProcessTaskUser> people, CancellationToken ct)
    {
        var result = new List<Assignee>();
        foreach (var e in people.Select(p => p.EmployeeId).OfType<int>().Distinct()) result.AddRange(await resolver.ManagersAsync(e, Today, ct));
        return result.DistinctBy(a => a.EmployeeId).ToList();
    }

    public async Task RunStepsAsync(ProcessNode node, ProcessRun run, CancellationToken ct)
    {
        var context = Context(run);
        var result = await actions.RunAsync(node.Steps, context, ct);
        run.Values = result.Values;
        foreach (var m in result.Messages) run.Instance.Log(EventKind.Automatic, m.Text, NowUtc, null, node.Key);
    }

    private ActionContext Context(ProcessRun run) => new() { Definition = run.Form, Values = run.Values, Extra = run.Extra?.ToDictionary() ?? [], Run = run, Date = Today };

    public async Task<ChildState> StartChildAsync(ProcessNode node, ProcessToken token, ProcessRun run, CancellationToken ct)
    {
        _childPending = true;
        long id;
        string title;
        try { (id, title) = await actions.CreateChildAsync(node.Steps[0], Context(run), ct); }
        finally { _childPending = false; }
        if (node.Steps[0].Target is { } link && run.Form.Fields.Any(f => f.Key == link)) run.Values[link].Take(new FieldValue { RefId = id, Title = title });
        run.Instance.Log(EventKind.Automatic, $"{node.Title}: {title} ساخته شد", NowUtc, null, node.Key);
        var subject = (await subjects.LoadAsync(SubjectReader.FormRecord, id, ct))!;
        if (await FindAsync(subject, SubjectReader.KeyOfForm(node.Steps[0].Form!), null, ct) is not { } found) return ChildState.None;
        var child = await BeginAsync(found.Process, found.Definition, subject, token, ct, run.Actor);
        // شاید همان لحظه تمام شده باشد؛ آن وقت بالادست خودش ادامه می‌دهد (EndedAsync با _starting خبر نمی‌دهد)
        return child.IsRunning ? ChildState.Waiting : child.ResultKind == ResultKind.Rejected ? ChildState.Rejected : ChildState.Approved;
    }

    /// <summary>توکن‌هایی که همین الان فرایند زیرمجموعه‌شان شروع می‌شود.</summary>
    private readonly HashSet<long> _starting = [];

    public Task NotifyAsync(IReadOnlyCollection<Assignee> people, string text, ProcessRun run, CancellationToken ct)
    {
        notifier.Add(people, text, run.Instance, run.Extra?.GetValueOrDefault("URL"));
        return Task.CompletedTask;
    }

    public async Task EndedAsync(ProcessRun run, CancellationToken ct)
    {
        var i = run.Instance;
        if (i.StartedBy > 0 && i.StartedBy != run.Actor.UserId)
            notifier.Add([new Assignee(null, i.StartedBy, i.StartedByName ?? "")], $"{i.Title}: {i.ResultTitle}", i, run.Extra?.GetValueOrDefault("URL"));
        if (i.ParentTokenId is not long parent || _starting.Contains(parent)) return;
        await db.SaveChangesAsync(ct);
        var parentId = await db.Instances.Where(p => p.Tokens.Any(t => t.Id == parent)).Select(p => (long?)p.Id).FirstOrDefaultAsync(ct);
        if (parentId is not long pid) return;
        var (up, subject) = await LoadAsync(pid, run.Actor, true, ct);
        var token = up.Instance.Tokens.First(t => t.Id == parent);
        await new ProcessEngine(this).ChildEndedAsync(up, token, i.Status == InstanceStatus.Cancelled ? ResultKind.Rejected : i.ResultKind, i.ResultTitle, ct);
        await PersistAsync(up, subject, ct);
    }
}

/// <summary>بسته نگه داشتن کار بعدی برنامه تا فرایند فرم تأیید شود (<see cref="ProcessDefinition.Gate"/>).</summary>
public class ProcessGate(IFormsDbContext db, SubjectReader subjects, TimeProvider clock) : IProcessGate
{
    private readonly Dictionary<string, List<(string Title, ProcessDefinition Definition)>> _gates = [];

    public async Task DemandApprovedAsync(string entity, long id, CancellationToken ct)
    {
        if (await BlockReasonAsync(entity, id, ct) is { } reason) throw new DomainException(reason);
    }

    public async Task<string?> BlockReasonAsync(string entity, long id, CancellationToken ct)
    {
        if (!_gates.TryGetValue(entity, out var gates))
            _gates[entity] = gates = (await db.Processes.AsNoTracking().Include(p => p.Versions).Where(p => p.Subject == entity && p.IsActive && p.CurrentVersion != null).ToListAsync(ct))
                .Select(p => (p.Title, ProcessDefinition.Parse(p.Published!.DefinitionJson))).Where(p => p.Item2.Gate).ToList();
        if (gates.Count == 0) return null;
        var last = await db.Instances.AsNoTracking().Where(i => i.EntityName == entity && i.EntityId == id).OrderByDescending(i => i.Id).Select(i => new { i.Status, i.ResultKind, i.ResultTitle }).FirstOrDefaultAsync(ct);
        if (last is { Status: InstanceStatus.Completed, ResultKind: ResultKind.Approved }) return null;
        if (await subjects.LoadAsync(entity, id, ct) is not { } subject) return null;
        var today = DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));
        // فرمی که شرط شروع فرایند را ندارد (مثلاً زیر سقف) آزاد است
        if (gates.FirstOrDefault(g => g.Definition.StartWhen?.IsTrue(new FormScope(g.Definition.Merge(subject.Definition), subject.Values), today) != false) is not { Title: { } title }) return null;
        return last switch
        {
            null => $"{subject.Title} هنوز به فرایند «{title}» فرستاده نشده است؛ اول از خود فرم برای تأیید بفرستیدش.",
            { Status: InstanceStatus.Running } => $"{subject.Title} هنوز در فرایند «{title}» است و تأیید نشده است.",
            _ => $"{subject.Title} در فرایند «{title}» تأیید نشده است ({last.ResultTitle}).",
        };
    }
}
