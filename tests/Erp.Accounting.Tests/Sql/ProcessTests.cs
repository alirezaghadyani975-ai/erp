using Erp.Accounting.Application.Vouchers;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Sales.Application;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>کاربران ساختگی برای مسئول مرحله‌ها؛ نقش ۷۰ = کاربران ۶ و ۷.</summary>
internal sealed class FakeUserDirectory : IUserDirectory
{
    private static readonly List<AppUserRef> Users = [new(1, "test", "کاربر یک"), new(5, "u5", "کاربر پنج"), new(6, "u6", "کاربر شش"), new(7, "u7", "کاربر هفت")];

    public Task<List<AppUserRef>> UsersAsync(CancellationToken ct) => Task.FromResult(Users);
    public Task<List<AssigneeRef>> RolesAsync(CancellationToken ct) => Task.FromResult<List<AssigneeRef>>([new(70, "نقش آزمایشی")]);
    public Task<List<AppUserRef>> InRolesAsync(IReadOnlyCollection<int> roleIds, CancellationToken ct) => Task.FromResult(roleIds.Contains(70) ? Users.Where(u => u.Id is 6 or 7).ToList() : []);
}

/// <summary>وب‌سرویس ساختگی: آخرین درخواست را نگه می‌دارد.</summary>
internal sealed class FakeHttpCaller : IHttpCaller
{
    public static (string Method, string Path, string? Body) Last;

    public Task<string> CallAsync(FormConnection connection, string method, string path, string? body, CancellationToken ct)
    {
        Last = (method, path, body);
        return Task.FromResult("""{"data":{"items":[{"price":1250}],"ok":true}}""");
    }

    public string Protect(string secret) => $"رمز:{secret.Length}";
}

/// <summary>موتور فرایند، شرط‌ها و نقشه بدون دیتابیس.</summary>
public class ProcessEngineTests
{
    private sealed class Host : IProcessHost
    {
        public DateTime NowUtc { get; set; } = new(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc);
        public DateOnly Today => DateOnly.FromDateTime(NowUtc);
        public List<string> Notices { get; } = [];
        public ChildState Child { get; set; } = ChildState.Waiting;
        public ResultKind? Ended { get; private set; }

        /// <summary>هر Ref یک نفر؛ مدیران = کاربر ۱۰۱، ۱۰۲ و ۱۰۳ به ترتیب.</summary>
        public Task<List<AssigneeSlot>> ResolveAsync(AssigneeRule rule, ProcessRun run, CancellationToken ct) => Task.FromResult(rule.Kind switch
        {
            AssigneeKind.ManagerChain => Enumerable.Range(101, 3).Select(i => new AssigneeSlot($"پست {i}", [new Assignee(i, i, $"مدیر {i}")])).ToList(),
            _ => rule.Refs.Select(r => new AssigneeSlot(null, [new Assignee(null, (int)r.Id, r.Title)])).ToList(),
        });

        public Task<List<Assignee>> ManagersOfAsync(IReadOnlyCollection<ProcessTaskUser> people, CancellationToken ct) => Task.FromResult<List<Assignee>>([new(9, 9, "بالادست")]);
        public Task RunStepsAsync(ProcessNode node, ProcessRun run, CancellationToken ct) => Task.CompletedTask;
        public Task<ChildState> StartChildAsync(ProcessNode node, ProcessToken token, ProcessRun run, CancellationToken ct) => Task.FromResult(Child);
        public Task NotifyAsync(IReadOnlyCollection<Assignee> people, string text, ProcessRun run, CancellationToken ct) { Notices.AddRange(people.Select(p => p.Name)); return Task.CompletedTask; }
        public Task EndedAsync(ProcessRun run, CancellationToken ct) { Ended = run.Instance.ResultKind; return Task.CompletedTask; }
    }

    private static AssigneeRule Users(params int[] ids) => new() { Kind = AssigneeKind.User, Refs = ids.Select(i => new AssigneeRef(i, $"کاربر {i}")).ToList() };

    private static ProcessNode Approval(ProcessDefinition p, string title, AssigneeRule who, TaskMode mode = TaskMode.Any) => p.Add(NodeKind.Task, title, n => (n.Assignee, n.Mode) = (who, mode));

    private static async Task<(ProcessRun Run, Host Host)> Start(ProcessDefinition p, FormDefinition? form = null, FormValues? values = null)
    {
        var host = new Host();
        var actor = new Actor(1, null, "فرستنده");
        var run = new ProcessRun(new ProcessInstance(1, 1, "test", 1, "فرم", actor, null, null, host.NowUtc), p, form ?? new FormDefinition(), values ?? new FormValues(), actor);
        await new ProcessEngine(host).StartAsync(run, default);
        return (run, host);
    }

    private static List<ProcessTask> Open(ProcessRun run) => run.Instance.Tasks.Where(t => t.State == TaskState.Open).ToList();

    private static async Task Decide(ProcessRun run, Host host, int user, string outcome, string? note = null)
    {
        host.NowUtc = host.NowUtc.AddMinutes(1);
        run.Actor = new Actor(user, null, $"کاربر {user}");
        var task = Open(run).First(t => t.Users.Any(u => u.UserId == user));
        await new ProcessEngine(host).DecideAsync(run, task, run.Process.Find(task.NodeKey)!.Outcomes.First(o => o.Title == outcome).Key, note, default);
    }

    [Fact]
    public void Templates_are_publishable_when_people_are_chosen()
    {
        var form = FormTemplates.Build("payment");
        foreach (var t in ProcessTemplates.All)
        {
            var p = ProcessTemplates.Build(t.Key, form);
            p.Owners.Add(new AssigneeRef(1, "مسئول"));
            foreach (var n in p.Nodes.Where(n => n.Assignee?.Kind == AssigneeKind.User)) n.Assignee!.Refs.Add(new AssigneeRef(5, "کاربر"));
            Assert.Empty(p.Errors(form));
            // نقشه: همه مرحله‌ها جا دارند، روی هم نمی‌افتند و همه خط‌ها کشیده می‌شوند
            var map = new ProcessLayout(p);
            Assert.Equal(p.Nodes.Count, map.Nodes.Count);
            foreach (var row in map.Nodes.GroupBy(n => n.Y))
                Assert.All(row.OrderBy(n => n.X).Zip(row.OrderBy(n => n.X).Skip(1)), x => Assert.True(x.Second.X - x.First.X >= ProcessLayout.NodeWidth));
            Assert.All(map.Nodes, n => Assert.True(n.X >= 0 && n.X + ProcessLayout.NodeWidth <= map.Width && n.Y + ProcessLayout.NodeHeight <= map.Height));
            Assert.Equal(p.Nodes.Sum(n => n.Links().Where(l => l.To is not null).Select(l => l.To).Distinct().Count()) + 1, map.Edges.Count);
        }
    }

    [Fact]
    public async Task Deadline_and_wait_skip_holidays_unless_told_otherwise()
    {
        // «الان» دوشنبه ۱۱ خرداد ۱۴۰۵ است؛ سه‌شنبه تعطیل
        var calendar = new Erp.SharedKernel.Calendar.WorkCalendar([new(1405, new HashSet<DayOfWeek> { DayOfWeek.Friday }, new Dictionary<DateOnly, bool> { [new(2026, 6, 2)] = true })]);
        var p = new ProcessDefinition();
        var first = Approval(p, "با تقویم", Users(5));
        var second = Approval(p, "روز معمولی", Users(6));
        var wait = p.Add(NodeKind.Wait, "انتظار", n => (n.Wait, n.WaitHours) = (WaitMode.Duration, 48));
        (first.DueHours, second.DueHours, second.CalendarDays) = (24, 24, true);
        ProcessDefinition.Outcome(first, "تأیید", OutcomeStyle.Approve, second.Key);
        ProcessDefinition.Outcome(second, "تأیید", OutcomeStyle.Approve, wait.Key);
        var (run, host) = await Start(p, new FormDefinition().With(calendar));
        Assert.Equal(new DateTime(2026, 6, 3, 8, 0, 0), Open(run).Single().DueAt);
        await Decide(run, host, 5, "تأیید");
        Assert.Equal(host.NowUtc.AddHours(24), Open(run).Single().DueAt);
        await Decide(run, host, 6, "تأیید");
        Assert.Equal(host.NowUtc.AddHours(72), run.Instance.Active.Single().DueAt);
    }

    [Fact]
    public async Task Parallel_paths_wait_for_each_other_and_reject_ends_all()
    {
        var p = new ProcessDefinition();
        var fork = p.Add(NodeKind.Fork, "با هم");
        var a = Approval(p, "الف", Users(5));
        var b = Approval(p, "ب", Users(6));
        var join = p.Add(NodeKind.Join, "رسیدن");
        var last = Approval(p, "آخر", Users(7));
        var (yes, no) = (p.Add(NodeKind.End, "تأیید شد"), p.Add(NodeKind.End, "رد شد", n => n.Result = OutcomeStyle.Reject));
        fork.Branches.AddRange([new NodeBranch { Title = "۱", Next = a.Key }, new NodeBranch { Title = "۲", Next = b.Key }]);
        foreach (var n in new[] { a, b })
        {
            ProcessDefinition.Outcome(n, "تأیید", OutcomeStyle.Approve, join.Key);
            ProcessDefinition.Outcome(n, "رد", OutcomeStyle.Reject, no.Key);
        }
        join.Next = last.Key;
        ProcessDefinition.Outcome(last, "تأیید", OutcomeStyle.Approve, yes.Key);

        var (run, host) = await Start(p);
        Assert.Equal(2, Open(run).Count);
        await Decide(run, host, 5, "تأیید");
        Assert.Equal("ب", Assert.Single(Open(run)).Title); // هنوز منتظر دومی
        await Decide(run, host, 6, "تأیید");
        Assert.Equal("آخر", Assert.Single(Open(run)).Title);
        await Decide(run, host, 7, "تأیید");
        Assert.Equal((ResultKind.Approved, "تأیید شد"), (host.Ended!.Value, run.Instance.ResultTitle));

        (run, host) = await Start(p);
        await Decide(run, host, 6, "رد");
        Assert.Equal(ResultKind.Rejected, host.Ended);
        Assert.Empty(Open(run));
        Assert.Empty(run.Instance.Active);

        // شاخه‌ای که به «رسیدن» نمی‌رود کسی را منتظر نمی‌گذارد
        b.Outcomes[0].Next = null;
        (run, host) = await Start(p);
        await Decide(run, host, 5, "تأیید");
        await Decide(run, host, 6, "تأیید");
        Assert.Equal("آخر", Assert.Single(Open(run)).Title);
    }

    [Theory]
    [InlineData(TaskMode.All, new[] { "تأیید", "تأیید", "تأیید" }, ResultKind.Approved)]
    [InlineData(TaskMode.All, new[] { "تأیید", "رد" }, ResultKind.Rejected)]
    [InlineData(TaskMode.Majority, new[] { "تأیید", "رد", "تأیید" }, ResultKind.Approved)]
    [InlineData(TaskMode.Majority, new[] { "رد", "رد" }, ResultKind.Rejected)]
    [InlineData(TaskMode.Sequence, new[] { "تأیید", "تأیید", "تأیید" }, ResultKind.Approved)]
    [InlineData(TaskMode.Any, new[] { "تأیید" }, ResultKind.Approved)]
    public async Task Several_people_decide(TaskMode mode, string[] votes, ResultKind result)
    {
        var p = new ProcessDefinition();
        var n = Approval(p, "رأی", Users(5, 6, 7), mode);
        var (yes, no) = (p.Add(NodeKind.End, "تأیید شد"), p.Add(NodeKind.End, "رد شد", x => x.Result = OutcomeStyle.Reject));
        ProcessDefinition.Outcome(n, "تأیید", OutcomeStyle.Approve, yes.Key);
        ProcessDefinition.Outcome(n, "رد", OutcomeStyle.Reject, no.Key);
        var (run, host) = await Start(p);
        Assert.Equal(mode switch { TaskMode.Any or TaskMode.Sequence => 1, _ => 3 }, Open(run).Count);
        for (var i = 0; i < votes.Length; i++)
        {
            Assert.True(run.Instance.IsRunning);
            await Decide(run, host, 5 + i, votes[i]);
        }
        Assert.Equal(result, host.Ended);
    }

    [Fact]
    public async Task Chain_return_and_repeat_and_required_note()
    {
        var p = new ProcessDefinition();
        var chain = Approval(p, "مدیران", new AssigneeRule { Kind = AssigneeKind.ManagerChain });
        var again = Approval(p, "دوباره", Users(103));
        again.SkipIfRepeated = true;
        var fix = Approval(p, "اصلاح", Users(1));
        var yes = p.Add(NodeKind.End, "تأیید شد");
        ProcessDefinition.Outcome(chain, "تأیید", OutcomeStyle.Approve, again.Key);
        ProcessDefinition.Outcome(chain, "برگشت", OutcomeStyle.Return, fix.Key, note: true);
        ProcessDefinition.Outcome(again, "تأیید", OutcomeStyle.Approve, yes.Key);
        ProcessDefinition.Outcome(fix, "ارسال", OutcomeStyle.Approve, chain.Key);

        var (run, host) = await Start(p);
        await Decide(run, host, 101, "تأیید");
        await Assert.ThrowsAsync<DomainException>(() => Decide(run, host, 102, "برگشت"));
        await Decide(run, host, 102, "برگشت", "مبلغ اشتباه است");
        Assert.Equal("اصلاح", Assert.Single(Open(run)).Title);
        await Decide(run, host, 1, "ارسال");
        foreach (var m in new[] { 101, 102, 103 }) await Decide(run, host, m, "تأیید"); // از اول زنجیره
        Assert.Equal(ResultKind.Approved, host.Ended); // نفر ۱۰۳ دوباره پرسیده نشد
        Assert.Contains(run.Instance.Events, e => e.Text.Contains("مرحله قبل را تأیید کرده بود"));
    }

    [Fact]
    public async Task Deadlines_waits_and_children()
    {
        var p = new ProcessDefinition();
        var first = Approval(p, "اول", Users(5));
        (first.DueHours, first.OnDue) = (10, OnDueAction.Escalate);
        var second = Approval(p, "دوم", Users(6));
        (second.DueHours, second.OnDue) = (5, OnDueAction.Decide);
        var wait = p.Add(NodeKind.Wait, "صبر", n => n.WaitHours = 24);
        var child = p.Add(NodeKind.SubProcess, "زیرمجموعه");
        var (yes, no) = (p.Add(NodeKind.End, "تأیید شد"), p.Add(NodeKind.End, "رد شد", n => n.Result = OutcomeStyle.Reject));
        ProcessDefinition.Outcome(first, "تأیید", OutcomeStyle.Approve, second.Key);
        second.DueOutcome = ProcessDefinition.Outcome(second, "بگذرد", OutcomeStyle.Other, wait.Key).Key;
        (wait.Next, child.Next, child.NextRejected) = (child.Key, yes.Key, no.Key);

        var (run, host) = await Start(p);
        var engine = new ProcessEngine(host);
        Assert.False(await engine.TickAsync(run, default));
        host.NowUtc = host.NowUtc.AddHours(11);
        Assert.True(await engine.TickAsync(run, default));
        Assert.Equal(["بالادست"], host.Notices);
        Assert.False(await engine.TickAsync(run, default)); // یک بار
        await Decide(run, host, 9, "تأیید"); // بالادست هم می‌تواند

        host.NowUtc = host.NowUtc.AddHours(6);
        await engine.TickAsync(run, default);
        Assert.Equal(wait.Key, Assert.Single(run.Instance.Active).NodeKey); // خودکار تصمیم گرفته شد
        host.NowUtc = host.NowUtc.AddHours(25);
        await engine.TickAsync(run, default);
        var token = Assert.Single(run.Instance.Active);
        Assert.Equal(child.Key, token.NodeKey);
        await engine.ChildEndedAsync(run, token, ResultKind.Rejected, "رد شد", default);
        Assert.Equal(ResultKind.Rejected, host.Ended);
    }

    [Fact]
    public async Task Nobody_goes_to_owner_or_is_skipped()
    {
        var p = new ProcessDefinition { Owners = [new AssigneeRef(1, "مسئول")] };
        var n = Approval(p, "خالی", Users());
        ProcessDefinition.Outcome(n, "تأیید", OutcomeStyle.Approve, null);
        var (run, _) = await Start(p);
        Assert.Equal("مسئول", Assert.Single(Open(run)).People);
        n.SkipIfNobody = true;
        var (skipped, host) = await Start(p);
        Assert.False(skipped.Instance.IsRunning);
        Assert.Equal(ResultKind.Neutral, host.Ended);
    }

    [Fact]
    public void Definition_errors_point_to_nodes()
    {
        var p = new ProcessDefinition();
        Assert.Contains(p.Errors(new FormDefinition()), e => e.Text.Contains("مرحله‌ای ندارد"));
        var c = p.Add(NodeKind.Condition, "شرط", n => n.Branches.Add(new NodeBranch { Title = "الف", When = new Condition { Clauses = [new ConditionClause { Key = "F9" }] } }));
        var act = p.Add(NodeKind.Action, "کار");
        p.Add(NodeKind.End, "جا مانده");
        (c.Next, act.Next) = (act.Key, c.Key);
        act.Steps.Add(new ActionStep { Kind = StepKind.Confirm, Text = "؟" });
        var errors = string.Join("\n", p.Errors(new FormDefinition()).Select(e => $"{e.Node} {e.Text}"));
        foreach (var part in new[] { "دیگر نیست", "دور می‌زند", "کاربر پشت صفحه", "هیچ مسیری", "مسئول فرایند" }) Assert.Contains(part, errors);

        // حذف مرحله، خط‌ها را به بعدی وصل می‌کند
        var end = p.Nodes[^1];
        act.Next = end.Key;
        p.Remove(act);
        Assert.Equal(end.Key, c.Next);
    }

    [Fact]
    public void Conditions_and_texts()
    {
        var d = FormTemplates.Build("purchase");
        string Key(string title) => d.AllFields.Single(f => f.Title == title).Key;
        var table = d.Fields.Single(f => f.IsTable);
        var v = new FormValues();
        v[Key("فوریت")].Text = "فوری";
        v[Key("تاریخ نیاز")].Date = new DateOnly(2026, 5, 1);
        var row = new FormRow();
        (row[Key("مقدار")].Number, row[Key("برآورد فی")].Number) = (3, 2000);
        v.Rows(table.Key).Add(row);
        FormEngine.Compute(d, v);
        var scope = new FormScope(d, v, Extra: new Dictionary<string, string?> { ["NO"] = "000012" });
        bool Is(string key, ConditionOp op, FieldValue? value = null, string? other = null) => new Condition { Clauses = [new ConditionClause { Key = key, Op = op, Value = value ?? new(), Other = other }] }.IsTrue(scope, new DateOnly(2026, 6, 1));
        Assert.True(Is(Key("فوریت"), ConditionOp.Equal, new() { Text = "فوری" }));
        Assert.True(Is(Key("جمع برآورد"), ConditionOp.Greater, new() { Number = 5999 }));
        Assert.False(Is(Key("جمع برآورد"), ConditionOp.Greater, new() { Number = 6000 }));
        Assert.True(Is(Key("تاریخ نیاز"), ConditionOp.Less, new() { Text = "today" }));
        Assert.True(Is($"SUM_{Key("مقدار")}", ConditionOp.Equal, new() { Number = 3 }));
        Assert.True(Is(Key("توضیحات"), ConditionOp.Empty));
        Assert.False(Is(Key("توضیحات"), ConditionOp.Equal, new() { Text = "x" }));
        Assert.Equal("درخواست 000012 به مبلغ 6,000 تا 1405/02/11", FormText.Render($"درخواست {{NO}} به مبلغ {{{Key("جمع برآورد")}}} تا {{{Key("تاریخ نیاز")}}}", scope));
        Assert.Contains("به فیلدی نمی‌رسد", Assert.Single(FormText.Errors("{F99}", d, null)));

        // تاریخ + روز
        Assert.Equal(new DateOnly(2026, 5, 11), ValueExpr.OfFormula($"{Key("تاریخ نیاز")} + 10").Resolve(scope, FieldType.Date, new DateOnly(2026, 6, 1), null).Date);
    }

    [Fact]
    public void Readable_json_round_trips_and_bad_answers_are_explained()
    {
        var form = FormTemplates.Build("leave");
        var text = FormJson.Export(form);
        Assert.Contains("\"Type\": \"Employee\"", text);
        Assert.Equal(form.ToJson(), FormJson.Import<FormDefinition>($"این هم طرح:\n```json\n{text}\n```").ToJson());
        Assert.Contains("پیدا نشد", Assert.Throws<DomainException>(() => FormJson.Import<FormDefinition>("متأسفم")).Message);
        Assert.Contains("طرح درستی نیست", Assert.Throws<DomainException>(() => FormJson.Import<FormDefinition>("""{"Fields":[{"Type":"Magic"}]}""")).Message);
        var p = ProcessTemplates.Build("amount", FormTemplates.Build("payment"));
        Assert.Equal(p.ToJson(), FormJson.Import<ProcessDefinition>(FormJson.Export(p)).ToJson());
    }
}

/// <summary>فرایند، دکمه و پرس‌وجو روی دیتابیس.</summary>
[Collection(SqlCollection.Name)]
public class ProcessTests(SqlFixture db)
{
    private static AssigneeRule User(int id) => new() { Kind = AssigneeKind.User, Refs = [new AssigneeRef(id, $"کاربر {id}")] };

    private async Task<(int Id, string Code)> Form(string title, FormDefinition d)
    {
        var id = await db.Run<FormDesignService, int>(s => s.CreateAsync(title, null, null, null, default));
        await db.Run<FormDesignService>(s => s.SaveDraftAsync(id, new SaveFormDraftRequest(title, null, null, d), default));
        await db.Run<FormDesignService, int>(s => s.PublishAsync(id, default));
        return (id, (await db.Run<FormDesignService, FormDesignDto>(s => s.GetAsync(id, default))).Code);
    }

    private async Task<int> Process(string title, string subject, ProcessDefinition p)
    {
        if (p.Owners.Count == 0) p.Owners.Add(new AssigneeRef(1, "کاربر یک"));
        var id = await db.Run<ProcessDesignService, int>(s => s.CreateAsync(title, subject, null, null, default));
        await db.Run<ProcessDesignService>(s => s.SaveDraftAsync(id, new SaveProcessDraftRequest(title, null, p), default));
        await db.Run<ProcessDesignService, int>(s => s.PublishAsync(id, default));
        return id;
    }

    private Task<long> Record(string code, FormValues v, string date = "1405/03/01") => db.Run<FormRecordService, long>(s => s.CreateAsync(code, new SaveFormRecordRequest(date, v), default));

    private static readonly SemaphoreSlim YearLock = new(1, 1);
    private static bool _year;

    /// <summary>سال مالی خود این تست‌ها.</summary>
    private async Task YearAsync()
    {
        await YearLock.WaitAsync();
        try
        {
            if (!_year) await db.Run<Erp.Accounting.Application.FiscalYears.FiscalYearService, short>(s => s.CreateAsync(1413, 1, default));
            _year = true;
        }
        finally { YearLock.Release(); }
    }


    private static FormValues Values(params (string Key, FieldValue Value)[] values) => new() { Fields = values.ToDictionary(v => v.Key, v => v.Value) };

    private Task<InboxDto> Inbox(InboxView view = InboxView.Open) => db.Run<ProcessTaskService, InboxDto>(s => s.ListAsync(view, null, null, default));

    private async Task<string> Decide(int user, long instance, string outcome, string? note = null, FormValues? values = null)
    {
        using var _ = TestAccess.As(new Restricted(user));
        var item = (await Inbox()).Items.Single(i => i.InstanceId == instance);
        var detail = await db.Run<ProcessTaskService, TaskDetailDto>(s => s.GetAsync(item.TaskId, default));
        return await db.Run<ProcessTaskService, string>(s => s.DecideAsync(item.TaskId, detail.Outcomes.Single(o => o.Title == outcome).Key, note, values, default));
    }

    private Task<int> Person(string last, params string[] roles) => db.Run<PersonService, int>(async s =>
    {
        var all = await s.GetRoleTypesAsync(false, default);
        return await s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "فرایند", LastName = last, RoleIds = roles.Select(r => all.Single(x => x.Code == r).Id).ToList() }, default);
    });

    [Fact]
    public async Task Form_moves_through_people_with_lock_edit_and_history()
    {
        if (!db.Enabled) return;
        var d = new FormDefinition();
        var title = d.Add(FieldType.Text, "موضوع", f => (f.Required, f.InList) = (true, true));
        var amount = d.Add(FieldType.Amount, "مبلغ", f => f.InList = true);
        var approvedAmount = d.Add(FieldType.Amount, "مبلغ مصوب");
        var (_, code) = await Form("درخواست فرایند تست", d);

        var p = new ProcessDefinition { StartTitle = "ارسال برای تأیید" };
        var opinion = p.AddField(FieldType.LongText, "نظر کارشناس");
        var check = p.Add(NodeKind.Task, "بررسی", n => (n.Assignee, n.Fields) = (User(5), new() { [opinion.Key] = FieldAccess.Required, [approvedAmount.Key] = FieldAccess.Edit }));
        var limit = p.Add(NodeKind.Condition, "سقف");
        var boss = p.Add(NodeKind.Task, "مدیران", n => (n.Assignee, n.Mode) = (new AssigneeRule { Kind = AssigneeKind.Role, Refs = [new AssigneeRef(70, "نقش")] }, TaskMode.All));
        var mark = p.Add(NodeKind.Action, "ثبت نتیجه", n => n.Steps =
        [
            new ActionStep { Kind = StepKind.SetField, Target = approvedAmount.Key, When = new Condition { Clauses = [new ConditionClause { Key = approvedAmount.Key, Op = ConditionOp.Empty }] }, Value = ValueExpr.OfField(amount.Key) },
            new ActionStep { Kind = StepKind.Notify, To = User(7), Text = "{TITLE} با مبلغ {" + approvedAmount.Key + "} تمام شد" },
        ]);
        var fix = p.Add(NodeKind.Task, "اصلاح", n => (n.Assignee, n.EditAll) = (new AssigneeRule { Kind = AssigneeKind.Requester }, true));
        var (yes, no) = (p.Add(NodeKind.End, "تأیید شد"), p.Add(NodeKind.End, "رد شد", n => n.Result = OutcomeStyle.Reject));
        ProcessDefinition.Outcome(check, "بررسی شد", OutcomeStyle.Approve, limit.Key);
        ProcessDefinition.Outcome(check, "برگشت", OutcomeStyle.Return, fix.Key, note: true);
        limit.Branches.Add(new NodeBranch { Title = "بیش از هزار", Next = boss.Key, When = new Condition { Clauses = [new ConditionClause { Key = amount.Key, Op = ConditionOp.Greater, Value = new() { Number = 1000 } }] } });
        limit.Next = mark.Key;
        ProcessDefinition.Outcome(boss, "تأیید", OutcomeStyle.Approve, mark.Key);
        ProcessDefinition.Outcome(boss, "رد", OutcomeStyle.Reject, no.Key);
        mark.Next = yes.Key;
        ProcessDefinition.Outcome(fix, "دوباره بفرست", OutcomeStyle.Approve, check.Key);
        await Process("فرایند تست کامل", $"form:{code}", p);

        var record = await Record(code, Values((title.Key, new() { Text = "خرید" }), (amount.Key, new() { Number = 5000 })));
        Assert.Equal("ارسال برای تأیید", (await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", record, default)))!.StartTitle);
        var run = await db.Run<ProcessTaskService, long>(s => s.StartAsync("FormRecord", record, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ProcessTaskService, long>(s => s.StartAsync("FormRecord", record, default)));

        // در فرایند قفل است
        var dto = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default));
        Assert.Contains("در فرایند است", dto.Lock);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService>(s => s.UpdateAsync(record, new SaveFormRecordRequest(dto.Date, dto.Values), default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService>(s => s.DeleteAsync(record, default)));

        // کاربر ۶ هنوز کاری ندارد و نه فرم را می‌بیند نه کار را
        var firstTask = (await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", record, default)))!.Tasks.Single();
        using (TestAccess.As(new Restricted(6)))
        {
            Assert.DoesNotContain((await Inbox()).Items, i => i.InstanceId == run);
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ProcessTaskService, TaskDetailDto>(s => s.GetAsync(firstTask.Id, default)));
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default)));
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ProcessTaskService, string>(s => s.DecideAsync(firstTask.Id, "O1", null, null, default)));
        }

        // کاربر ۵ بی‌مجوز فرم هم می‌بیند؛ برگشت توضیح می‌خواهد
        using (TestAccess.As(new Restricted(5)))
        {
            Assert.NotNull(await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default)));
            var t = await db.Run<ProcessTaskService, TaskDetailDto>(s => s.GetAsync(firstTask.Id, default));
            Assert.Equal((true, 2), (t.CanAct, t.Editable.Count));
            Assert.Contains("الزامی", (await Assert.ThrowsAsync<DomainException>(() => db.Run<ProcessTaskService, string>(s => s.DecideAsync(firstTask.Id, "O1", null, t.Values, default)))).Message);
        }
        await Assert.ThrowsAsync<DomainException>(() => Decide(5, run, "برگشت"));
        await Decide(5, run, "برگشت", "مبلغ را درست کنید");

        // درخواست‌کننده (کاربر ۱) همه فیلدها را اصلاح می‌کند
        var values = Values((title.Key, new() { Text = "خرید لپ‌تاپ" }), (amount.Key, new() { Number = 6000 }));
        await Decide(1, run, "دوباره بفرست", null, values);
        dto = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default));
        Assert.Equal(("خرید لپ‌تاپ", 6000m), (dto.Values[title.Key].Text, dto.Values[amount.Key].Number));

        // فقط فیلد باز همین مرحله پذیرفته می‌شود
        await Decide(5, run, "بررسی شد", null, Values((title.Key, new() { Text = "دستکاری" }), (opinion.Key, new() { Text = "مناسب است" }), (approvedAmount.Key, new() { Number = 5500 })));
        dto = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default));
        Assert.Equal(("خرید لپ‌تاپ", 5500m), (dto.Values[title.Key].Text, dto.Values[approvedAmount.Key].Number));
        await Decide(6, run, "تأیید");
        Assert.Contains("تأیید شد", await Decide(7, run, "تأیید"));

        using (TestAccess.As(new Restricted(7))) Assert.Contains((await db.Run<ProcessTaskService, List<NoticeDto>>(s => s.NoticesAsync(default))), n => n.Text == "درخواست فرایند تست 000001 با مبلغ 5,500 تمام شد" && !n.Read);
        Assert.Contains(await db.Run<ProcessTaskService, List<NoticeDto>>(s => s.NoticesAsync(default)), n => n.Text.Contains("تأیید شد"));
        var (state, map, _, _, _, _) = await db.Run<ProcessTaskService, (ProcessStateDto State, InstanceMapDto Map, string Title, string Url, bool CanOpenForm, bool CanManage)>(s => s.RunAsync(run, default));
        Assert.Equal((InstanceStatus.Completed, "تأیید شد"), (state.Status!.Value, state.Result));
        Assert.Contains(map.Events, e => e.Note == "مبلغ را درست کنید" && e.UserName == "کاربر پنج");
        Assert.Contains((await Inbox(InboxView.Mine)).Items, i => i.InstanceId == run && i.Outcome == "تأیید شد");

        // بعد از تأیید قفل می‌ماند تا مسئول بازش کند
        await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService>(s => s.UpdateAsync(record, new SaveFormRecordRequest(dto.Date, dto.Values), default)));
        await db.Run<ProcessMonitorService>(s => s.UnlockAsync(run, default));
        await db.Run<FormRecordService>(s => s.UpdateAsync(record, new SaveFormRecordRequest(dto.Date, dto.Values), default));

        foreach (var (key, _, _) in ProcessMonitorService.Reports) Assert.NotEmpty((await db.Run<ProcessMonitorService, Erp.SharedKernel.Reports.ReportTable>(s => s.ReportAsync(key, null, null, default))).Rows);
        await db.Run<FormRecordService>(s => s.DeleteAsync(record, default)); // سابقه فرایندش هم می‌رود
    }

    [Fact]
    public async Task Delegate_cancel_deadline_and_monitor()
    {
        if (!db.Enabled) return;
        var d = new FormDefinition();
        var name = d.Add(FieldType.Text, "نام");
        var (_, code) = await Form("فرم ارجاع تست", d);
        var p = new ProcessDefinition { Start = StartMode.OnCreate, StartWhen = new Condition { Clauses = [new ConditionClause { Key = name.Key, Op = ConditionOp.NotEqual, Value = new() { Text = "بی‌فرایند" } }] } };
        var n = p.Add(NodeKind.Task, "کار", x => (x.Assignee, x.DueHours, x.OnDue) = (User(5), 1, OnDueAction.Remind));
        ProcessDefinition.Outcome(n, "انجام شد", OutcomeStyle.Approve, null);
        await Process("فرایند ارجاع تست", $"form:{code}", p);

        var free = await Record(code, Values((name.Key, new() { Text = "بی‌فرایند" })));
        Assert.Null(await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", free, default)));
        var record = await Record(code, Values((name.Key, new() { Text = "با فرایند" }))); // خودکار شروع شد
        var state = (await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", record, default)))!;
        var (run, task) = (state.InstanceId!.Value, state.Tasks.Single().Id);
        using (TestAccess.As(new Restricted(6))) await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ProcessTaskService>(s => s.DelegateAsync(task, 6, null, default)));
        using (TestAccess.As(new Restricted(5)))
        {
            await db.Run<ProcessTaskService>(s => s.DelegateAsync(task, 6, "لطفاً ببین", default));
            Assert.DoesNotContain((await Inbox()).Items, i => i.InstanceId == run);
        }
        using (TestAccess.As(new Restricted(6))) Assert.Contains((await Inbox()).Items, i => i.InstanceId == run);

        // مهلت گذشته: کار زمان‌بندی‌شده یک بار یادآوری می‌کند
        await using (var c = new SqlConnection(SqlFixture.ConnectionString))
        {
            await c.OpenAsync();
            await using var cmd = new SqlCommand($"UPDATE wf.Tasks SET DueAt = DATEADD(HOUR, -2, SYSUTCDATETIME()) WHERE Id = {task}", c);
            await cmd.ExecuteNonQueryAsync();
        }
        Assert.Contains(run, await db.Run<ProcessRuntime, List<long>>(s => s.DueAsync(default)));
        await db.Run<ProcessRuntime>(s => s.TickAsync(run, default));
        Assert.DoesNotContain(run, await db.Run<ProcessRuntime, List<long>>(s => s.DueAsync(default)));
        using (TestAccess.As(new Restricted(6)))
        {
            Assert.Contains(await db.Run<ProcessTaskService, List<NoticeDto>>(s => s.NoticesAsync(default)), x => x.Text.Contains("گذشته"));
            Assert.True((await Inbox()).Items.Single(i => i.InstanceId == run).Late);
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ProcessMonitorService>(s => s.CancelAsync(run, null, default)));
        }
        Assert.Contains((await db.Run<ProcessMonitorService, (List<MonitorRowDto> Rows, bool More)>(s => s.ListAsync(null, InstanceStatus.Running, true, "شش", default))).Rows, x => x.Id == run && x.Late);

        await db.Run<ProcessMonitorService>(s => s.CancelAsync(run, "اشتباه بود", default));
        Assert.Null((await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default))).Lock);
        Assert.NotNull((await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", record, default)))!.StartTitle); // دوباره می‌شود فرستاد
    }

    [Fact]
    public async Task Built_in_quote_is_locked_and_gated_until_approved()
    {
        if (!db.Enabled) return;
        await YearAsync();
        var customer = await Person("پیش‌فاکتور", RoleCodes.Customer);
        var item = await Service();
        var p = new ProcessDefinition { Start = StartMode.OnCreate, Gate = true, StartWhen = new Condition { Clauses = [new ConditionClause { Key = "F2", Op = ConditionOp.Greater, Value = new() { Number = 1000 } }] } };
        var limit = p.AddField(FieldType.Number, "تخفیف مجاز");
        var n = p.Add(NodeKind.Task, "تأیید فروش", x => (x.Assignee, x.Fields) = (User(5), new() { [limit.Key] = FieldAccess.Edit }));
        var (yes, no) = (p.Add(NodeKind.End, "تأیید شد"), p.Add(NodeKind.End, "رد شد", x => x.Result = OutcomeStyle.Reject));
        ProcessDefinition.Outcome(n, "تأیید", OutcomeStyle.Approve, yes.Key);
        ProcessDefinition.Outcome(n, "رد", OutcomeStyle.Reject, no.Key);
        n.Fields["F2"] = FieldAccess.Edit;
        var error = await Assert.ThrowsAsync<DomainException>(() => Process("تأیید پیش‌فاکتور خراب", "Quote", p));
        Assert.Contains("فیلدهای فرم خود برنامه", error.Message);
        n.Fields.Remove("F2");
        var process = await Process("تأیید پیش‌فاکتور تست", "Quote", p);
        try
        {
            SaveQuoteRequest Request(decimal price) => new("1413/04/01", null, customer, "تست فرایند", null, [new SalesLineRequest(item, 1, price)]);
            SaveSalesInvoiceRequest Invoice(long quote, decimal price) => new("1413/04/02", customer, Erp.Sales.Domain.TaxInvoiceType.WithBuyer, Erp.Sales.Domain.SettlementMethod.Credit, null, null, null, [new SalesLineRequest(item, 1, price)], null, quote);

            var small = await db.Run<QuoteService, long>(s => s.CreateAsync(Request(500), default)); // زیر سقف: بی‌فرایند و آزاد
            await db.Run<SalesInvoiceService, long>(s => s.CreateAsync(Invoice(small, 500), default));

            var quote = await db.Run<QuoteService, long>(s => s.CreateAsync(Request(5000), default));
            var state = (await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("Quote", quote, default)))!;
            Assert.Equal("تأیید فروش", state.Tasks.Single().Title); // با ثبت پیش‌فاکتور در همان تراکنش
            Assert.Contains("در فرایند است", (await Assert.ThrowsAsync<DomainException>(() => db.Run<QuoteService>(s => s.UpdateAsync(quote, Request(6000), default)))).Message);
            Assert.Contains("در فرایند است", (await Assert.ThrowsAsync<DomainException>(() => db.Run<QuoteService>(s => s.DeleteAsync(quote, default)))).Message);
            Assert.Contains("تأیید نشده", (await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesInvoiceService, long>(s => s.CreateAsync(Invoice(quote, 5000), default)))).Message);

            using (TestAccess.As(new Restricted(5)))
            {
                var t = await db.Run<ProcessTaskService, TaskDetailDto>(s => s.GetAsync(state.Tasks[0].Id, default));
                Assert.Equal((5000m, false), (t.Values["F2"].Number, t.CanOpenForm));
                Assert.Equal([limit.Key], t.Editable);
            }
            await Decide(5, state.InstanceId!.Value, "تأیید", null, Values((limit.Key, new() { Number = 7 }), ("F2", new() { Number = 1 })));
            await db.Run<QuoteService>(s => s.SetStatusAsync(quote, Erp.Sales.Domain.QuoteStatus.Accepted, default)); // گردش خود برنامه آزاد است
            Assert.Contains("قفل است", (await Assert.ThrowsAsync<DomainException>(() => db.Run<QuoteService>(s => s.UpdateAsync(quote, Request(6000), default)))).Message);
            await db.Run<SalesInvoiceService, long>(s => s.CreateAsync(Invoice(quote, 5000), default));
        }
        finally { await db.Run<ProcessDesignService>(s => s.SetActiveAsync(process, false, default)); }
    }

    private async Task<int> Service()
    {
        var goods = (await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی");
        var group = await db.Run<ItemGroupService, int>(x => x.CreateAsync(new SaveItemGroupRequest("خدمت تست فرایند", ItemKind.Service, goods.SalesAccountId, goods.SalesReturnAccountId, null, null), default));
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)))[0].Id;
        return await db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, "خدمت تست فرایند", group, unit, VatExempt: true, SalesPrice: 100), default));
    }

    [Fact]
    public async Task Buttons_fill_fields_create_forms_and_vouchers()
    {
        if (!db.Enabled) return;
        await YearAsync();
        var person = await Person("دکمه", RoleCodes.Customer, RoleCodes.Supplier);
        var target = new FormDefinition();
        var who = target.Add(FieldType.Person, "شخص", f => f.Required = true);
        var sum = target.Add(FieldType.Amount, "جمع");
        var targetRows = target.Add(FieldType.Table, "ردیف‌ها");
        var targetText = target.AddTo(targetRows.Columns, FieldType.Text, "شرح");
        var (_, targetCode) = await Form("فرم مقصد دکمه", target);

        var receivable = await Scalar("SELECT a.Code FROM fin.PostingTemplates t JOIN fin.PostingTemplateLines l ON l.TemplateId = t.Id JOIN fin.Accounts a ON a.Id = l.AccountId WHERE t.SourceDocType = 'sls_invoice' AND l.LineKey = 'receivable'");
        var plain = await Scalar("SELECT TOP (1) a.Code FROM fin.Accounts a WHERE a.[Level] = 3 AND a.IsActive = 1 AND NOT EXISTS (SELECT 1 FROM fin.AccountDetailLevels d WHERE d.AccountId = a.Id) ORDER BY a.Code");
        var connection = await Connection();
        var d = new FormDefinition();
        var customer = d.Add(FieldType.Person, "مشتری");
        var balance = d.Add(FieldType.Amount, "مانده", f => f.Locked = true);
        customer.Steps.Add(new ActionStep { Kind = StepKind.Query, Query = "std.person_balance", Args = { ["person"] = ValueExpr.OfField(customer.Key) }, Outputs = { ["balance"] = balance.Key } });
        var lines = d.Add(FieldType.Table, "اقلام");
        var text = d.AddTo(lines.Columns, FieldType.Text, "شرح");
        var qty = d.AddTo(lines.Columns, FieldType.Number, "مقدار");
        var twice = d.AddTo(lines.Columns, FieldType.Number, "دو برابر");
        d.AddTo(lines.Columns, FieldType.Button, "حساب کن", f => f.Steps = [new ActionStep { Kind = StepKind.SetField, Target = twice.Key, Value = ValueExpr.OfFormula($"{qty.Key} * 2") }]);
        var rowButton = lines.Columns[^1];
        var link = d.Add(FieldType.CustomForm, "فرم ساخته‌شده", f => f.Source = targetCode);
        var voucher = d.Add(FieldType.AppDocument, "سند", f => f.Source = "Voucher");
        var price = d.Add(FieldType.Amount, "قیمت سایت");
        var make = d.Add(FieldType.Button, "بساز", f => (f.InView, f.Steps) = (true,
        [
            new ActionStep { Kind = StepKind.Stop, Text = "ردیفی ندارد", When = new Condition { Clauses = [new ConditionClause { Key = $"COUNT_{lines.Key}", Op = ConditionOp.Equal, Value = new() { Number = 0 } }] } },
            new ActionStep { Kind = StepKind.CreateRecord, Form = targetCode, Target = link.Key, Open = true, Map = { [who.Key] = ValueExpr.OfField(customer.Key), [sum.Key] = ValueExpr.OfFormula($"SUM_{qty.Key} * 10") }, RowsFrom = lines.Key, RowsTo = targetRows.Key, RowMap = { [targetText.Key] = ValueExpr.OfText($"کپی {{{text.Key}}}") } },
            new ActionStep { Kind = StepKind.Voucher, Text = "سند {TITLE}", Target = voucher.Key, Lines = [new VoucherStepLine { Account = receivable, Details = [ValueExpr.OfField(customer.Key)], Debit = $"SUM_{qty.Key} * 10" }, new VoucherStepLine { Account = plain, Credit = $"SUM_{qty.Key} * 10" }] },
            new ActionStep { Kind = StepKind.Http, Connection = connection, Page = "price/{" + customer.Key + "}", Text = "{\"name\":\"{" + customer.Key + "}\"}", Outputs = { ["data.items.0.price"] = price.Key } },
        ]));
        d.BeforeSave.Add(new ActionStep { Kind = StepKind.SetField, EachRow = lines.Key, Target = text.Key, When = new Condition { Clauses = [new ConditionClause { Key = text.Key, Op = ConditionOp.Empty }] }, Value = ValueExpr.OfText("بی‌شرح") });
        var (_, code) = await Form("فرم دکمه تست", d);

        // تغییر فیلد: مانده شخص می‌آید
        var values = Values((customer.Key, new() { RefId = person, Title = "فرایند دکمه" }));
        var row = new FormRow();
        (row[text.Key].Text, row[qty.Key].Number) = ("الف", 3);
        values.Rows(lines.Key).AddRange([row, new FormRow { Cells = { [qty.Key] = new() { Number = 4 } } }]);
        var result = await db.Run<FormRecordService, ActionResult>(s => s.EventAsync(code, null, new FormEventRequest(customer.Key, null, -1, "1413/03/01", values), false, default));
        Assert.Equal(0m, result.Values[balance.Key].Number);

        // دکمه ردیف فقط همان ردیف
        result = await db.Run<FormRecordService, ActionResult>(s => s.EventAsync(code, null, new FormEventRequest(rowButton.Key, lines.Key, 1, "1413/03/01", result.Values), false, default));
        Assert.Equal((null, 8m), (result.Values.Rows(lines.Key)[0][twice.Key].Number, result.Values.Rows(lines.Key)[1][twice.Key].Number));

        // در پیش‌نمایش چیزی ساخته نمی‌شود
        var preview = await db.Run<FormDesignService, ActionResult>(s => s.PreviewAsync(d, new FormEventRequest(make.Key, null, -1, "1413/03/01", result.Values.Copy()), result.Values, default));
        Assert.Equal(3, preview.Messages.Count(m => m.Text.Contains("در فرم واقعی")));
        Assert.Empty((await db.Run<FormRecordService, FormRecordListDto>(s => s.ListAsync(targetCode, null, null, null, default))).Rows);

        var record = await Record(code, result.Values, "1413/03/01");
        var saved = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default));
        Assert.Equal("بی‌شرح", saved.Values.Rows(lines.Key)[1][text.Key].Text); // «پیش از ذخیره» در سرویس

        // دکمه روی فرم ثبت‌شده: فرم مقصد، سند پیش‌نویس، وب‌سرویس؛ نتیجه در خود رکورد
        result = await db.Run<FormRecordService, ActionResult>(s => s.EventAsync(code, record, new FormEventRequest(make.Key, null, -1, null, new FormValues()), true, default));
        saved = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default));
        var made = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(saved.Values[link.Key].RefId!.Value, default));
        Assert.Equal((70m, "کپی الف", 1250m), (made.Values[sum.Key].Number, made.Values.Rows(targetRows.Key)[0][targetText.Key].Text, saved.Values[price.Key].Number));
        Assert.Equal($"/f/{targetCode}/{made.Id}", result.Url);
        var v = await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(saved.Values[voucher.Key].RefId!.Value, default));
        Assert.Equal((Erp.Accounting.Domain.Vouchers.VoucherStatus.Draft, 70m, "سند فرم دکمه تست 000001"), (v.Status, v.Lines.Sum(l => l.Debit), v.Description));
        Assert.Equal("فرایند دکمه", v.Lines.Single(l => l.Debit > 0).Details[0]!.Title);
        Assert.Equal(("POST", "{\"name\":\"فرایند دکمه\"}"), (FakeHttpCaller.Last.Method, FakeHttpCaller.Last.Body));

        // کار نیمه‌تمام همه را برمی‌گرداند: ساخت فرم مقصد بی‌شخص ممکن نیست
        var empty = await Record(code, new FormValues { Tables = { [lines.Key] = [new FormRow { Cells = { [qty.Key] = new() { Number = 1 } } }] } });
        Assert.Contains("ساخته نشد", (await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService, ActionResult>(s => s.EventAsync(code, empty, new FormEventRequest(make.Key, null, -1, null, new FormValues()), true, default)))).Message);
    }

    private static async Task<string> Scalar(string sql)
    {
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand(sql, c);
        return (await cmd.ExecuteScalarAsync())!.ToString()!;
    }

    private async Task<string> Connection()
    {
        await db.Run<ConnectionService>(s => s.SaveAsync(null, new SaveConnectionRequest("سرویس تست", "https://example.test/api", "Authorization", "abc"), default));
        var c = (await db.Run<ConnectionService, List<ConnectionDto>>(s => s.ListAsync(default))).Single(x => x.Title == "سرویس تست");
        Assert.True(c.HasSecret);
        Assert.Contains("دوباره وارد کنید", (await Assert.ThrowsAsync<DomainException>(() => db.Run<ConnectionService>(s => s.SaveAsync(c.Id, new SaveConnectionRequest("سرویس تست", "https://other.test", "Authorization", null), default)))).Message);
        return c.Code;
    }

    [Fact]
    public async Task Queries_run_read_only_in_a_sandbox()
    {
        if (!db.Enabled) return;
        Task<QueryResult> Run(string sql, params (QueryField Field, FieldValue Value)[] args) =>
            db.Run<QueryService, QueryResult>(s => s.TestAsync(sql, args.Select(a => a.Field).ToList(), args.ToDictionary(a => a.Field.Name, a => a.Value), default));
        var r = await Run("DECLARE @x INT = 2; SELECT @x * @n AS result, @d AS day", (new QueryField { Name = "n", Type = FieldType.Number }, new() { Number = 21 }), (new QueryField { Name = "d", Type = FieldType.Date }, new() { Date = new DateOnly(2026, 1, 2) }));
        Assert.Equal((42m, FieldType.Date), (Convert.ToDecimal(r.Rows[0][0]), r.Columns[1].Type));

        foreach (var bad in new[]
        {
            "UPDATE base.Persons SET DisplayName = N'x'; SELECT 1 AS a", "DELETE frm.Queries; SELECT 1 AS a", "CREATE TABLE dbo.Hack (Id INT); SELECT 1 AS a", "REVERT; UPDATE base.Persons SET Notes = N'x'; SELECT 1 AS a",
            "SELECT * FROM frm.Connections", "SELECT Payload AS p FROM base.UserStates", "SELECT name FROM master.sys.sql_logins WHERE password_hash IS NOT NULL; EXEC xp_cmdshell 'dir'", "EXECUTE AS USER = 'dbo'; SELECT 1 AS a", "SELECT 1", "SELECT",
        })
            await Assert.ThrowsAsync<DomainException>(() => Run(bad));
        Assert.True((await Run("SELECT TOP (60) o.object_id AS id FROM sys.all_objects o")).More);

        // همه پرس‌وجوهای آماده اجرا می‌شوند و ستون‌هایشان همان است که گفته‌اند
        foreach (var q in ReadyQueries.All)
        {
            var x = await Run(q.Sql, q.Shape.Inputs.Select(i => (i, new FieldValue { RefId = i.Type.IsReference() ? 1 : null, Text = i.Type == FieldType.Text ? "1" : null })).ToArray());
            var names = x.Columns.Select(c => c.Name).ToHashSet();
            Assert.All(q.Shape.Outputs, o => { Assert.Contains(o.Name, names); if (o.TitleColumn is not null) Assert.Contains(o.TitleColumn, names); });
        }

        await Person("پرس‌وجو", RoleCodes.Customer);
        var id = await db.Run<QueryService, int>(s => s.SaveAsync(null, new SaveQueryRequest("پرس‌وجوی تست", null, "SELECT COUNT(*) AS n FROM base.Persons WHERE @p IS NULL OR Id = @p",
            new QueryShape { Inputs = [new() { Name = "p", Title = "شخص", Type = FieldType.Person, Optional = true }], Outputs = [new() { Name = "n", Title = "تعداد", Type = FieldType.Number }] }), default));
        var code = (await db.Run<QueryService, QueryDto>(s => s.GetAsync(id, default))).Code;
        var d = new FormDefinition();
        var count = d.Add(FieldType.Number, "تعداد");
        d.OnNew.Add(new ActionStep { Kind = StepKind.Query, Query = $"q.{code}", Outputs = { ["n"] = count.Key } });
        var (_, form) = await Form("فرم پرس‌وجو تست", d);
        Assert.True((await db.Run<FormRecordService, NewFormDto>(s => s.NewAsync(form, default))).Values[count.Key].Number > 0);
        Assert.Contains("به کار رفته", (await Assert.ThrowsAsync<DomainException>(() => db.Run<QueryService>(s => s.DeleteAsync(id, default)))).Message);

        // طراحی که خودش مجوز دیدن مانده را ندارد نمی‌تواند آن را در فرم بگذارد
        using var _ = TestAccess.As(new Restricted(5, FormsPermissions.Design));
        var other = new FormDefinition();
        var (p, b) = (other.Add(FieldType.Person, "شخص"), other.Add(FieldType.Amount, "مانده"));
        p.Steps.Add(new ActionStep { Kind = StepKind.Query, Query = "std.person_balance", Args = { ["person"] = ValueExpr.OfField(p.Key) }, Outputs = { ["balance"] = b.Key } });
        await Assert.ThrowsAsync<ForbiddenException>(() => Form("فرم بی‌مجوز تست", other));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run("SELECT 1 AS a"));
    }

    [Fact]
    public async Task Sub_form_process_returns_its_result_and_linked_forms_are_found()
    {
        if (!db.Enabled) return;
        var child = new FormDefinition();
        var childName = child.Add(FieldType.Text, "نام", f => f.Required = true);
        var (_, childCode) = await Form("فرم زیرمجموعه تست", child);
        var cp = new ProcessDefinition();
        var ct = cp.Add(NodeKind.Task, "نظر", n => n.Assignee = User(6));
        var (cy, cn) = (cp.Add(NodeKind.End, "تأیید شد"), cp.Add(NodeKind.End, "رد شد", n => n.Result = OutcomeStyle.Reject));
        ProcessDefinition.Outcome(ct, "تأیید", OutcomeStyle.Approve, cy.Key);
        ProcessDefinition.Outcome(ct, "رد", OutcomeStyle.Reject, cn.Key);
        await Process("فرایند زیرمجموعه تست", $"form:{childCode}", cp);

        var d = new FormDefinition();
        var name = d.Add(FieldType.Text, "نام");
        var link = d.Add(FieldType.CustomForm, "پیوند", f => f.Source = childCode);
        d.Add(FieldType.AppDocument, "پیش‌فاکتور", f => f.Source = "Quote");
        var (_, code) = await Form("فرم بالادست تست", d);
        var p = new ProcessDefinition();
        var sub = p.Add(NodeKind.SubProcess, "گرفتن نظر", n => n.Steps = [new ActionStep { Kind = StepKind.CreateRecord, Form = childCode, Target = link.Key, Map = { [childName.Key] = ValueExpr.OfText($"برای {{{name.Key}}}") } }]);
        (sub.Next, sub.NextRejected) = (p.Add(NodeKind.End, "تأیید شد").Key, p.Add(NodeKind.End, "رد شد", n => n.Result = OutcomeStyle.Reject).Key);
        await Process("فرایند بالادست تست", $"form:{code}", p);

        foreach (var (vote, result) in new[] { ("تأیید", ResultKind.Approved), ("رد", ResultKind.Rejected) })
        {
            var record = await Record(code, Values((name.Key, new() { Text = "علی" })));
            var run = await db.Run<ProcessTaskService, long>(s => s.StartAsync("FormRecord", record, default));
            var childId = (await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default))).Values[link.Key].RefId!.Value;
            Assert.Equal("برای علی", (await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(childId, default))).Values[childName.Key].Text);
            var childRun = (await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", childId, default)))!.InstanceId!.Value;
            await Decide(6, childRun, vote);
            Assert.Equal(result, (await db.Run<ProcessTaskService, ProcessStateDto?>(s => s.StateAsync("FormRecord", record, default)))!.ResultKind);
            Assert.True(run > 0);
        }

        // فرم وابسته به فرم خود برنامه
        var links = await db.Run<FormCatalogService, LinkedFormsDto>(s => s.LinkedAsync("Quote", "/sales/quotes/77", default));
        Assert.Contains(links.Forms, f => f.Code == code);
        var fresh = await db.Run<FormRecordService, NewFormDto>(s => s.NewAsync(code, default, ("Quote", 77, "پیش‌فاکتور 000077", "/sales/quotes/77")));
        await Record(code, fresh.Values);
        Assert.Contains((await db.Run<FormCatalogService, LinkedFormsDto>(s => s.LinkedAsync("Quote", "/sales/quotes/77", default))).Records, r => r.Title.StartsWith("فرم بالادست تست"));
    }

    [Fact]
    public async Task Built_in_subjects_and_simulation_and_prompts_work()
    {
        if (!db.Enabled) return;
        // SQL همه فرم‌های برنامه درست است (رکورد ناموجود = null)
        foreach (var s in BuiltInSubject.All) Assert.Null(await db.Run<SubjectReader, SubjectData?>(r => r.LoadAsync(s.Entity, -1, default)));
        var form = FormTemplates.Build("payment");
        var p = ProcessTemplates.Build("amount", form);
        p.Owners.Add(new AssigneeRef(1, "کاربر یک"));
        foreach (var n in p.Nodes.Where(n => n.Assignee!?.Kind == AssigneeKind.Manager)) n.Assignee = User(n.Title.Contains("بالاتر") ? 6 : 5);
        var amount = ProcessTemplates.AmountOf(form)!;
        var big = Values((amount.Key, new() { Number = 900_000_000 }));
        var r1 = await db.Run<ProcessDesignService, SimulationDto>(s => s.SimulateAsync(p, form, big, null, null, [], default));
        var first = r1.Tasks.Single();
        Assert.Equal(("کاربر پنج", null), (first.People, r1.Result));
        var r2 = await db.Run<ProcessDesignService, SimulationDto>(s => s.SimulateAsync(p, form, big, null, null, [new(first.Index, first.Outcomes[0].Key)], default));
        Assert.Equal("کاربر شش", r2.Tasks.Single().People);
        var small = await db.Run<ProcessDesignService, SimulationDto>(s => s.SimulateAsync(p, form, Values((amount.Key, new() { Number = 5 })), null, null, [new(first.Index, first.Outcomes[0].Key)], default));
        Assert.Equal(ResultKind.Approved, small.ResultKind);

        Assert.Contains("std.stock", await db.Run<AiAssistService, string>(s => s.FormPromptAsync("فرم وام", new FormDefinition(), default)));
        Assert.Contains(amount.Key, await db.Run<AiAssistService, string>(s => s.ProcessPromptAsync("تأیید", p, form, "وجه", default)));
        var schema = await db.Run<AiAssistService, string>(s => s.QueryPromptAsync("فروش", null, default));
        Assert.Contains("sls.SalesInvoices: ", schema);
        Assert.DoesNotContain("SecretData", schema);

        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand("UPDATE TOP (1) wf.ProcessVersions SET VersionNo = VersionNo", c);
        if (await new SqlCommand("SELECT COUNT(*) FROM wf.ProcessVersions", c).ExecuteScalarAsync() is > 0) Assert.Equal(50491, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);
    }
}
