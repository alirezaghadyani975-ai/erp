using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;

namespace Erp.Forms.Domain;

/// <summary>یک اجرا با همه چیزی که مرحله‌ها لازم دارند: طرح، فرم موضوع و مقدارها. موتور فقط همین را می‌شناسد؛ آزمایش در طراحی هم با همین است.</summary>
public sealed class ProcessRun(ProcessInstance instance, ProcessDefinition process, FormDefinition form, FormValues values, Actor actor)
{
    public ProcessInstance Instance { get; } = instance;
    public ProcessDefinition Process { get; } = process;
    /// <summary>فیلدهای فرم موضوع و فیلدهای فرایند با هم.</summary>
    public FormDefinition Form { get; } = form;
    public FormValues Values { get; set; } = values;
    /// <summary>کسی که همین الان کاری کرده.</summary>
    public Actor Actor { get; set; } = actor;
    public IReadOnlyDictionary<string, string?>? Extra { get; set; }

    public FormScope Scope => new(Form, Values, Extra: Extra);
}

/// <summary>وضعیت فرایند زیرمجموعه بعد از شروع؛ None = آن فرم فرایندی ندارد و منتظر نمی‌مانیم.</summary>
public enum ChildState : byte { Waiting, None, Approved, Rejected }

/// <summary>کارهایی که موتور از بیرون لازم دارد. در اجرا واقعی است؛ در آزمایش طراحی چیزی ثبت نمی‌کند.</summary>
public interface IProcessHost
{
    DateTime NowUtc { get; }
    DateOnly Today { get; }

    /// <summary>کارهای هم‌ردیف یک مرحله؛ خالی = کسی پیدا نشد.</summary>
    Task<List<AssigneeSlot>> ResolveAsync(AssigneeRule rule, ProcessRun run, CancellationToken ct);

    /// <summary>مدیران یک مسئول (برای مهلت گذشته).</summary>
    Task<List<Assignee>> ManagersOfAsync(IReadOnlyCollection<ProcessTaskUser> people, CancellationToken ct);

    Task RunStepsAsync(ProcessNode node, ProcessRun run, CancellationToken ct);

    /// <summary>ساخت فرم زیرمجموعه و شروع فرایندش.</summary>
    Task<ChildState> StartChildAsync(ProcessNode node, ProcessToken token, ProcessRun run, CancellationToken ct);

    Task NotifyAsync(IReadOnlyCollection<Assignee> people, string text, ProcessRun run, CancellationToken ct);

    /// <summary>فرایند تمام یا لغو شد (بالادست منتظر خبر می‌شود).</summary>
    Task EndedAsync(ProcessRun run, CancellationToken ct);
}

/// <summary>
/// حرکت کار در مرحله‌ها. هر «توکن» جایی است که کار الان هست؛ مسیر موازی چند توکن دارد. «رسیدن همه مسیرها» وقتی باز می‌شود که
/// هیچ توکن فعال دیگری نتواند به آن برسد؛ پس شاخه‌ای که زودتر تمام شده یا رد شده کسی را منتظر نمی‌گذارد.
/// </summary>
public sealed class ProcessEngine(IProcessHost host)
{
    /// <summary>سقف مرحله‌هایی که یک حرکت پشت سر هم می‌رود (جلوی دور بی‌پایان).</summary>
    private const int MaxMoves = 500;

    /// <summary>فاصله سنجش دوباره «انتظار تا شرط».</summary>
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(5);

    private int _moves;

    public async Task StartAsync(ProcessRun run, CancellationToken ct)
    {
        run.Instance.Log(EventKind.Started, "به فرایند فرستاده شد", host.NowUtc, run.Actor);
        await EnterAsync(run, run.Process.First, null, ct);
        await SettleAsync(run, ct);
    }

    /// <summary>تصمیم یک نفر درباره یک کار.</summary>
    public async Task DecideAsync(ProcessRun run, ProcessTask task, string outcomeKey, string? note, CancellationToken ct)
    {
        if (!run.Instance.IsRunning || task.State != TaskState.Open) throw new DomainException("این کار دیگر باز نیست؛ شاید همکار دیگری انجامش داده است.");
        var node = Node(run, task.NodeKey);
        var outcome = node.Outcomes.FirstOrDefault(o => o.Key == outcomeKey) ?? throw new DomainException("این تصمیم در این مرحله نیست.");
        if (outcome.NoteRequired && string.IsNullOrWhiteSpace(note)) throw new DomainException($"برای «{outcome.Title}» توضیح لازم است.");
        await DecideCoreAsync(run, node, task, outcome, note, ct);
        await SettleAsync(run, ct);
    }

    private async Task DecideCoreAsync(ProcessRun run, ProcessNode node, ProcessTask task, NodeOutcome outcome, string? note, CancellationToken ct)
    {
        task.Decide(outcome, note, run.Actor, host.NowUtc);
        run.Instance.Log(EventKind.Decided, $"{node.Title}: {outcome.Title}", host.NowUtc, run.Actor, node.Key, note);
        var all = run.Instance.Tasks.Where(t => ReferenceEquals(t.Token, task.Token)).ToList();
        if (Conclude(node, all, outcome) is not { } final)
        {
            // در تأیید نوبتی نفر بعد
            if (ModeOf(node) == TaskMode.Sequence) all.Where(t => t.State == TaskState.Waiting).OrderBy(t => t.OrderNo).FirstOrDefault()?.Open(After(run, node, node.DueHours), host.NowUtc);
            return;
        }
        foreach (var t in all.Where(t => t.State is TaskState.Open or TaskState.Waiting)) t.Cancel();
        task.Token.Leave(TokenStatus.Passed, host.NowUtc);
        await EnterAsync(run, final.Next, node.Key, ct);
    }

    /// <summary>پایان یک مدت از الان، با تقویم کاری شرکت؛ بدون تقویم همان ساعت‌های معمولی.</summary>
    private DateTime? After(ProcessRun run, ProcessNode node, int? hours) =>
        hours is not int h ? null : node.CalendarDays ? host.NowUtc.AddHours(h) : run.Form.Calendar.AddHoursUtc(host.NowUtc, h);

    private static TaskMode ModeOf(ProcessNode node) => node.Assignee?.Kind == AssigneeKind.ManagerChain ? TaskMode.Sequence : node.Mode;

    /// <summary>تصمیم نهایی مرحله، یا null تا بقیه هم نظر بدهند.</summary>
    private static NodeOutcome? Conclude(ProcessNode node, List<ProcessTask> all, NodeOutcome last)
    {
        var mode = ModeOf(node);
        if (all.Count == 1 || mode == TaskMode.Any) return last;
        if (mode != TaskMode.Majority) return last.Style != OutcomeStyle.Approve || !all.Any(t => t.State is TaskState.Open or TaskState.Waiting) ? last : null;
        NodeOutcome Of(ProcessTask t) => node.Outcomes.First(o => o.Key == t.OutcomeKey);
        var done = all.Where(t => t.State == TaskState.Done).Select(Of).ToList();
        var yes = done.Where(o => o.Style == OutcomeStyle.Approve).ToList();
        var no = done.Where(o => o.Style != OutcomeStyle.Approve).ToList();
        if (yes.Count * 2 > all.Count) return yes[0];
        return no.Count * 2 >= all.Count ? no[^1] : null;
    }

    private async Task EnterAsync(ProcessRun run, string? key, string? from, CancellationToken ct)
    {
        while (key is not null && run.Instance.IsRunning)
        {
            if (++_moves > MaxMoves) throw new DomainException("این فرایند پشت سر هم دور می‌زند و متوقف شد؛ طرحش را اصلاح کنید.");
            var node = Node(run, key);
            var token = run.Instance.Enter(node.Key, from, host.NowUtc);
            string? next;
            switch (node.Kind)
            {
                case NodeKind.Task:
                    if (await OpenTasksAsync(run, node, token, ct) is not { } skipped) return;
                    next = skipped.Next;
                    break;
                case NodeKind.Condition:
                    var branch = node.Branches.FirstOrDefault(b => b.When?.IsTrue(run.Scope, host.Today) == true);
                    run.Instance.Log(EventKind.Automatic, $"{node.Title}: {branch?.Title ?? "در غیر این صورت"}", host.NowUtc, null, node.Key);
                    next = branch is null ? node.Next : branch.Next;
                    break;
                case NodeKind.Action:
                    try { await host.RunStepsAsync(node, run, ct); }
                    catch (DomainException ex) { throw new DomainException($"مرحله خودکار «{node.Title}» انجام نشد: {ex.Message}"); }
                    run.Instance.Log(EventKind.Automatic, node.Title, host.NowUtc, null, node.Key);
                    next = node.Next;
                    break;
                case NodeKind.Fork:
                    token.Leave(TokenStatus.Passed, host.NowUtc);
                    foreach (var b in node.Branches.Where(b => b.Next is not null && b.When?.IsTrue(run.Scope, host.Today) != false).ToList()) await EnterAsync(run, b.Next, node.Key, ct);
                    return;
                case NodeKind.Join: return; // SettleAsync تصمیم می‌گیرد
                case NodeKind.Wait:
                    token.DueAt = node.Wait switch
                    {
                        WaitMode.Duration => After(run, node, node.WaitHours ?? 0),
                        // شروع همان روز به وقت ایران
                        WaitMode.UntilDate => run.Values[node.WaitField ?? ""].Date is { } d ? PersianDate.IranDayStartUtc(d) : host.NowUtc,
                        _ => host.NowUtc + CheckEvery, // شرط هر چند دقیقه دوباره سنجیده می‌شود
                    };
                    if (!WaitIsOver(run, node, token)) return;
                    next = node.Next;
                    break;
                case NodeKind.SubProcess:
                    var child = await host.StartChildAsync(node, token, run, ct);
                    if (child == ChildState.Waiting) return;
                    next = child == ChildState.Rejected ? node.NextRejected : node.Next;
                    break;
                default:
                    token.Leave(TokenStatus.Passed, host.NowUtc);
                    await EndAsync(run, node.Result switch { OutcomeStyle.Approve => ResultKind.Approved, OutcomeStyle.Reject => ResultKind.Rejected, _ => ResultKind.Neutral }, node.Title, ct);
                    return;
            }
            token.Leave(TokenStatus.Passed, host.NowUtc);
            (from, key) = (key, next);
        }
    }

    /// <summary>ساخت کارهای یک مرحله. خروجی: اگر مرحله بی‌کار رد شد، تصمیمش؛ null = منتظر آدم‌ها.</summary>
    private async Task<NodeOutcome?> OpenTasksAsync(ProcessRun run, ProcessNode node, ProcessToken token, CancellationToken ct)
    {
        var rule = node.Assignee ?? new AssigneeRule();
        var slots = await host.ResolveAsync(rule, run, ct);
        var approve = node.Outcomes.FirstOrDefault(o => o.Style == OutcomeStyle.Approve) ?? node.Outcomes[0];
        if (node.SkipIfRepeated && slots.Count > 0 && LastApprover(run) is { } last)
        {
            var others = slots.Where(s => !s.People.Any(p => p.Is(last))).ToList();
            if (others.Count == 0 || (others.Count < slots.Count && ModeOf(node) == TaskMode.Any))
            {
                run.Instance.Log(EventKind.Automatic, $"{node.Title}: {approve.Title}، چون {last.Name} مرحله قبل را تأیید کرده بود", host.NowUtc, null, node.Key);
                return approve;
            }
            slots = others;
        }
        if (slots.Count == 0)
        {
            if (node.SkipIfNobody)
            {
                run.Instance.Log(EventKind.Automatic, $"{node.Title}: مسئولی پیدا نشد و از این مرحله گذشت", host.NowUtc, null, node.Key);
                return approve;
            }
            run.Instance.Log(EventKind.Moved, $"{node.Title}: مسئولی پیدا نشد ({rule.Describe(run.Form, run.Process)}) و به مسئول فرایند رسید", host.NowUtc, null, node.Key);
            slots = [new AssigneeSlot("مسئول فرایند", run.Process.Owners.Select(o => new Assignee(null, (int)o.Id, o.Title)).ToList())];
        }
        var mode = ModeOf(node);
        // «هر کدام زودتر» یک کار مشترک است
        if (mode == TaskMode.Any && slots.Count > 1)
            slots = [new AssigneeSlot(string.Join("، ", slots.Select(s => s.Role).OfType<string>().Distinct()) is { Length: > 0 } r ? r : null, slots.SelectMany(s => s.People).DistinctBy(p => (p.EmployeeId, p.EmployeeId is null ? p.UserId : null)).ToList())];
        for (var i = 0; i < slots.Count; i++) run.Instance.AddTask(token, node, slots[i], i + 1, mode != TaskMode.Sequence || i == 0, After(run, node, node.DueHours), host.NowUtc);
        return null;
    }

    /// <summary>کسی که آخرین تصمیم را گرفته، اگر تأیید بوده است.</summary>
    private static Assignee? LastApprover(ProcessRun run)
    {
        var t = run.Instance.Tasks.Where(t => t.State == TaskState.Done).OrderByDescending(t => t.DoneAt).ThenByDescending(t => t.Id).FirstOrDefault();
        if (t?.DoneBy is not int user || run.Process.Find(t.NodeKey)?.Outcomes.FirstOrDefault(o => o.Key == t.OutcomeKey)?.Style != OutcomeStyle.Approve) return null;
        return new Assignee(t.Users.FirstOrDefault(u => u.UserId == user)?.EmployeeId, user, t.DoneByName ?? "");
    }

    /// <summary>باز کردن نقطه‌های رسیدن، و پایان وقتی هیچ توکنی نمانده است.</summary>
    private async Task SettleAsync(ProcessRun run, CancellationToken ct)
    {
        while (run.Instance.IsRunning)
        {
            var active = run.Instance.Active.ToList();
            var ready = active.Where(t => Node(run, t.NodeKey).Kind == NodeKind.Join).GroupBy(t => t.NodeKey)
                .FirstOrDefault(g => !active.Any(t => t.NodeKey != g.Key && run.Process.Reachable(t.NodeKey).Contains(g.Key)));
            if (ready is null)
            {
                if (active.Count == 0) await EndAsync(run, ResultKind.Neutral, "انجام شد", ct);
                return;
            }
            foreach (var t in ready) t.Leave(TokenStatus.Passed, host.NowUtc);
            if (Node(run, ready.Key).Next is { } next) await EnterAsync(run, next, ready.Key, ct);
        }
    }

    private async Task EndAsync(ProcessRun run, ResultKind kind, string title, CancellationToken ct)
    {
        run.Instance.Finish(InstanceStatus.Completed, kind, title, kind == ResultKind.Approved && !run.Process.UnlockAfterApproval, host.NowUtc);
        run.Instance.Log(EventKind.Ended, title, host.NowUtc);
        await host.EndedAsync(run, ct);
    }

    public async Task CancelAsync(ProcessRun run, string? note, CancellationToken ct)
    {
        if (!run.Instance.IsRunning) throw new DomainException("این فرایند دیگر در جریان نیست.");
        run.Instance.Finish(InstanceStatus.Cancelled, null, "لغو شد", false, host.NowUtc);
        run.Instance.Log(EventKind.Cancelled, "فرایند لغو شد", host.NowUtc, run.Actor, null, note);
        await host.EndedAsync(run, ct);
    }

    /// <summary>پایان فرایند زیرمجموعه؛ لغو مثل رد حساب می‌شود.</summary>
    public async Task ChildEndedAsync(ProcessRun run, ProcessToken token, ResultKind? result, string? title, CancellationToken ct)
    {
        if (!run.Instance.IsRunning || token.Status != TokenStatus.Active) return;
        var node = Node(run, token.NodeKey);
        token.Leave(TokenStatus.Passed, host.NowUtc);
        var approved = result is ResultKind.Approved or ResultKind.Neutral;
        run.Instance.Log(EventKind.Automatic, $"{node.Title}: {title ?? (approved ? "تأیید شد" : "رد شد")}", host.NowUtc, null, node.Key);
        await EnterAsync(run, approved ? node.Next : node.NextRejected, node.Key, ct);
        await SettleAsync(run, ct);
    }

    private bool WaitIsOver(ProcessRun run, ProcessNode node, ProcessToken token) =>
        node.Wait == WaitMode.UntilTrue ? node.Until?.IsTrue(run.Scope, host.Today) == true : token.DueAt <= host.NowUtc;

    /// <summary>کار زمان‌بندی‌شده: پایان انتظارها و کارهای مهلت‌گذشته. خروجی: چیزی عوض شد؟</summary>
    public async Task<bool> TickAsync(ProcessRun run, CancellationToken ct)
    {
        var changed = false;
        run.Actor = Actor.System;
        foreach (var token in run.Instance.Active.Where(t => Node(run, t.NodeKey).Kind == NodeKind.Wait).ToList())
        {
            var node = Node(run, token.NodeKey);
            if (token.Status != TokenStatus.Active) continue;
            if (!WaitIsOver(run, node, token))
            {
                if (node.Wait == WaitMode.UntilTrue) token.DueAt = host.NowUtc + CheckEvery;
                continue;
            }
            token.Leave(TokenStatus.Passed, host.NowUtc);
            run.Instance.Log(EventKind.Automatic, $"{node.Title}: انتظار تمام شد", host.NowUtc, null, node.Key);
            await EnterAsync(run, node.Next, node.Key, ct);
            changed = true;
        }
        foreach (var task in run.Instance.Tasks.Where(t => t.State == TaskState.Open && t.LateAt is null && t.DueAt < host.NowUtc).ToList())
        {
            if (task.State != TaskState.Open) continue; // کار دیگری در همین نوبت مرحله را بست
            var node = Node(run, task.NodeKey);
            changed = true;
            switch (node.OnDue)
            {
                case OnDueAction.Decide when node.Outcomes.FirstOrDefault(o => o.Key == node.DueOutcome) is { } outcome:
                    task.Late([], host.NowUtc);
                    await DecideCoreAsync(run, node, task, outcome, "مهلت این کار گذشت و خودکار انجام شد.", ct);
                    break;
                case OnDueAction.Escalate:
                    var managers = await host.ManagersOfAsync(task.Users, ct);
                    task.Late(managers, host.NowUtc);
                    run.Instance.Log(EventKind.Overdue, managers.Count == 0 ? $"{node.Title}: مهلت گذشت؛ مدیر بالاتری پیدا نشد"
                        : $"{node.Title}: مهلت گذشت و به {string.Join("، ", managers.Select(m => m.Name))} هم رسید", host.NowUtc, null, node.Key);
                    await host.NotifyAsync(managers, $"مهلت «{node.Title}» برای {run.Instance.Title} گذشته و به شما هم رسیده است.", run, ct);
                    break;
                default:
                    task.Late([], host.NowUtc);
                    if (node.OnDue == OnDueAction.None) break;
                    run.Instance.Log(EventKind.Overdue, $"{node.Title}: مهلت {task.People} گذشت", host.NowUtc, null, node.Key);
                    await host.NotifyAsync(task.Users.Select(u => u.Person).ToList(), $"مهلت «{node.Title}» برای {run.Instance.Title} گذشته است.", run, ct);
                    break;
            }
        }
        await SettleAsync(run, ct);
        return changed;
    }

    private static ProcessNode Node(ProcessRun run, string key) => run.Process.Find(key) ?? throw new DomainException($"مرحله {key} در طرح فرایند نیست.");
}
