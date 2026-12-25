using System.Text.Json.Serialization;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Forms.Domain;

// ---------------------------------------------------------------------- مسئول

/// <summary>چه کسی یک مرحله را انجام می‌دهد. شماره‌ها در طرح ذخیره‌شده‌اند؛ عوض نشوند.</summary>
public enum AssigneeKind : byte
{
    /// <summary>مدیر درخواست‌کننده در چارت؛ Levels = چند پله بالاتر.</summary>
    Manager = 1,
    /// <summary>همه مدیران پله به پله تا رده یا تعداد پله مشخص.</summary>
    ManagerChain = 2,
    Position = 3,
    /// <summary>رئیس یک واحد (ثابت یا از فیلد فرم).</summary>
    UnitHead = 4,
    Employee = 5,
    User = 6,
    /// <summary>همه کاربران یک نقش برنامه.</summary>
    Role = 7,
    Requester = 8,
    /// <summary>کارمندی که در فیلد فرم آمده.</summary>
    Field = 9,
    /// <summary>کسی که مرحله دیگری را انجام داده.</summary>
    Actor = 10
}

/// <summary>چند نفر چطور تأیید می‌کنند.</summary>
public enum TaskMode : byte
{
    /// <summary>هر کدام زودتر انجام داد.</summary>
    Any = 1,
    /// <summary>همه، هم‌زمان.</summary>
    All = 2,
    /// <summary>همه، به نوبت.</summary>
    Sequence = 3,
    /// <summary>بیش از نصف.</summary>
    Majority = 4
}

public sealed record AssigneeRef(long Id, string Title);

public sealed class AssigneeRule
{
    public AssigneeKind Kind { get; set; } = AssigneeKind.Manager;
    /// <summary>پله بالاتر (مدیر = ۱) یا حداکثر پله در زنجیره (خالی = تا بالاترین).</summary>
    public int? Levels { get; set; }
    /// <summary>زنجیره تا این رده (base.LookupItems فهرست org_rank) بالا می‌رود.</summary>
    public AssigneeRef? UntilRank { get; set; }
    /// <summary>پست‌ها، واحد، کارمندان، کاربران یا نقش‌ها بر اساس نوع.</summary>
    public List<AssigneeRef> Refs { get; set; } = [];
    /// <summary>فیلد فرم (کارمند یا واحد سازمانی)، یا کلید مرحله در «انجام‌دهنده مرحله».</summary>
    public string? Field { get; set; }

    public static string TitleOf(AssigneeKind kind) => kind switch
    {
        AssigneeKind.Manager => "مدیر درخواست‌کننده", AssigneeKind.ManagerChain => "مدیران پله به پله", AssigneeKind.Position => "یک پست سازمانی", AssigneeKind.UnitHead => "رئیس یک واحد",
        AssigneeKind.Employee => "کارمند مشخص", AssigneeKind.User => "کاربر مشخص", AssigneeKind.Role => "کاربران یک نقش", AssigneeKind.Requester => "خود درخواست‌کننده",
        AssigneeKind.Field => "کارمندی که در فرم آمده", _ => "انجام‌دهنده یک مرحله دیگر",
    };

    public string Describe(FormDefinition def, ProcessDefinition? process) => Kind switch
    {
        AssigneeKind.Manager => Levels is null or 1 ? "مدیر مستقیم" : $"مدیر، {Levels} پله بالاتر",
        AssigneeKind.ManagerChain => UntilRank is not null ? $"مدیران پله به پله تا «{UntilRank.Title}»" : Levels is int n ? $"مدیران تا {n} پله" : "همه مدیران تا بالا",
        AssigneeKind.UnitHead => Field is not null ? $"رئیسِ «{FormText.NameOf(Field, def)}»" : $"رئیس {Names}",
        AssigneeKind.Requester => "درخواست‌کننده", AssigneeKind.Field => $"«{FormText.NameOf(Field, def)}»",
        AssigneeKind.Actor => $"انجام‌دهنده «{process?.Find(Field)?.Title ?? "؟"}»",
        AssigneeKind.Role => $"نقش {Names}", _ => Names,
    };

    [JsonIgnore] private string Names => Refs.Count == 0 ? "؟" : string.Join("، ", Refs.Select(r => r.Title));

    public IEnumerable<string> Errors(FormDefinition def, ProcessDefinition? process)
    {
        switch (Kind)
        {
            case AssigneeKind.Position or AssigneeKind.Employee or AssigneeKind.User or AssigneeKind.Role when Refs.Count == 0: yield return $"{TitleOf(Kind)} انتخاب نشده است."; break;
            case AssigneeKind.UnitHead when Field is null && Refs.Count == 0: yield return "واحد انتخاب نشده است."; break;
            case AssigneeKind.UnitHead when Field is not null && def.Fields.FirstOrDefault(f => f.Key == Field)?.Type != FieldType.OrgUnit: yield return "فیلد واحد سازمانی دیگر نیست."; break;
            case AssigneeKind.Field when def.Fields.FirstOrDefault(f => f.Key == Field)?.Type != FieldType.Employee: yield return "فیلد کارمند دیگر نیست."; break;
            case AssigneeKind.Actor when process?.Find(Field)?.Kind != NodeKind.Task: yield return "مرحله‌ای که انجام‌دهنده‌اش خواسته شده دیگر نیست."; break;
        }
    }
}

// ---------------------------------------------------------------------- مرحله

public enum NodeKind : byte
{
    /// <summary>کار یک یا چند نفر: تأیید، بررسی، تکمیل.</summary>
    Task = 1,
    Condition = 2,
    /// <summary>کارهای خودکار.</summary>
    Action = 3,
    /// <summary>چند مسیر هم‌زمان.</summary>
    Fork = 4,
    /// <summary>صبر تا همه مسیرهای هم‌زمان برسند.</summary>
    Join = 5,
    /// <summary>صبر تا زمان یا شرط.</summary>
    Wait = 6,
    /// <summary>ساخت فرم دیگر و صبر تا پایان فرایند آن.</summary>
    SubProcess = 7,
    End = 8
}

public enum OutcomeStyle : byte { Approve = 1, Reject = 2, Return = 3, Other = 4 }

/// <summary>یک دکمه تصمیم در کارتابل و مرحله بعدش.</summary>
public sealed class NodeOutcome
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public OutcomeStyle Style { get; set; } = OutcomeStyle.Approve;
    public string? Next { get; set; }
    public bool NoteRequired { get; set; }
}

/// <summary>یک شاخه: در شرط به ترتیب بررسی می‌شود؛ در مسیر موازی همه (آن‌ها که شرط دارند فقط اگر درست بود).</summary>
public sealed class NodeBranch
{
    public string Title { get; set; } = "";
    public Condition? When { get; set; }
    public string? Next { get; set; }
}

public enum OnDueAction : byte
{
    None = 0,
    Remind = 1,
    /// <summary>به مدیرِ مسئول هم داده می‌شود.</summary>
    Escalate = 2,
    /// <summary>یک تصمیم خودکار.</summary>
    Decide = 3
}

public enum WaitMode : byte { Duration = 1, UntilDate = 2, UntilTrue = 3 }

/// <summary>دسترسی یک فیلد در یک مرحله.</summary>
public enum FieldAccess : byte { Read = 0, Edit = 1, Required = 2, Hidden = 3 }

public sealed class ProcessNode
{
    public string Key { get; set; } = "";
    public NodeKind Kind { get; set; }
    public string Title { get; set; } = "";
    /// <summary>مرحله بعد (شرط: وقتی هیچ شاخه‌ای درست نبود). خالی = پایان همین مسیر.</summary>
    public string? Next { get; set; }

    // کار افراد
    public AssigneeRule? Assignee { get; set; }
    public TaskMode Mode { get; set; } = TaskMode.Any;
    public List<NodeOutcome> Outcomes { get; set; } = [];
    public string? Help { get; set; }
    /// <summary>فیلدهایی که در این مرحله باز، اجباری یا پنهان‌اند؛ بقیه فقط دیده می‌شوند.</summary>
    public Dictionary<string, FieldAccess> Fields { get; set; } = [];
    /// <summary>همه فیلدهای فرم قابل اصلاح (برگشت به درخواست‌کننده).</summary>
    public bool EditAll { get; set; }
    /// <summary>مهلت به ساعت؛ روزهای تعطیل تقویم کاری حساب نمی‌شود، مگر <see cref="CalendarDays"/>.</summary>
    public int? DueHours { get; set; }
    /// <summary>مهلت یا انتظار این مرحله با روزهای معمولی (با تعطیلات) حساب شود.</summary>
    public bool CalendarDays { get; set; }
    public OnDueAction OnDue { get; set; }
    public string? DueOutcome { get; set; }
    /// <summary>اگر مسئولی پیدا نشد، با اولین تصمیم رد شود؛ وگرنه به مسئول فرایند می‌رود.</summary>
    public bool SkipIfNobody { get; set; }
    /// <summary>اگر همین فرد مرحله تأیید قبلی را انجام داده، دوباره پرسیده نشود.</summary>
    public bool SkipIfRepeated { get; set; }
    /// <summary>مسئول می‌تواند کار را به دیگری بدهد.</summary>
    public bool NoDelegate { get; set; }

    // شرط و موازی
    public List<NodeBranch> Branches { get; set; } = [];

    // خودکار، و ساخت فرم زیرمجموعه (یک کار CreateRecord)
    public List<ActionStep> Steps { get; set; } = [];

    // انتظار
    public WaitMode Wait { get; set; }
    public int? WaitHours { get; set; }
    public string? WaitField { get; set; }
    public Condition? Until { get; set; }

    /// <summary>زیرمجموعه: مسیر وقتی فرایندش «رد» تمام شد.</summary>
    public string? NextRejected { get; set; }

    /// <summary>پایان.</summary>
    public OutcomeStyle Result { get; set; }

    /// <summary>همه مقصدها با برچسب خط.</summary>
    public IEnumerable<(string? Label, string? To)> Links() => Kind switch
    {
        NodeKind.Task => Outcomes.Select(o => ((string?)o.Title, o.Next)),
        NodeKind.Condition => Branches.Select(b => ((string?)b.Title, b.Next)).Append(("در غیر این صورت", Next)),
        NodeKind.Fork => Branches.Select(b => ((string?)b.Title, b.Next)),
        NodeKind.SubProcess => [("تأیید شد", Next), ("رد شد", NextRejected)],
        NodeKind.End => [],
        _ => [(null, Next)],
    };

    /// <summary>عوض کردن یک مقصد در همه جای مرحله.</summary>
    public void Relink(string from, string? to)
    {
        if (Next == from) Next = to;
        if (NextRejected == from) NextRejected = to;
        foreach (var o in Outcomes.Where(o => o.Next == from)) o.Next = to;
        foreach (var b in Branches.Where(b => b.Next == from)) b.Next = to;
    }

    public static string TitleOf(NodeKind kind) => kind switch
    {
        NodeKind.Task => "کار افراد", NodeKind.Condition => "شرط", NodeKind.Action => "کار خودکار", NodeKind.Fork => "مسیرهای هم‌زمان", NodeKind.Join => "رسیدن همه مسیرها",
        NodeKind.Wait => "انتظار", NodeKind.SubProcess => "فرم زیرمجموعه", _ => "پایان",
    };
}

public enum StartMode : byte
{
    /// <summary>کاربر دکمه «ارسال» را می‌زند.</summary>
    Manual = 1,
    /// <summary>همین که فرم ثبت شد.</summary>
    OnCreate = 2
}

/// <summary>طرح یک فرایند. مثل فرم‌ساز JSON است و کلید مرحله‌ها (N1، N2، ...) ثابت می‌ماند.</summary>
public sealed class ProcessDefinition
{
    public const int MaxNodes = 150;

    public StartMode Start { get; set; } = StartMode.Manual;
    /// <summary>متن دکمه شروع.</summary>
    public string? StartTitle { get; set; }
    /// <summary>فقط فرم‌هایی که این شرط را دارند به فرایند می‌روند.</summary>
    public Condition? StartWhen { get; set; }
    public string? First { get; set; }
    public List<ProcessNode> Nodes { get; set; } = [];
    /// <summary>فیلدهایی که خود فرایند در مرحله‌ها می‌گیرد (PF1، ...)؛ برای فرم‌های خود برنامه هم کار می‌کند.</summary>
    public FormDefinition Form { get; set; } = new();
    /// <summary>کاربرانی که کارِ بی‌مسئول به آن‌ها می‌رسد.</summary>
    public List<AssigneeRef> Owners { get; set; } = [];
    /// <summary>بعد از «تأیید» هم فرم باز نشود برای اصلاح.</summary>
    public bool UnlockAfterApproval { get; set; }
    /// <summary>کار بعدی برنامه (مثلاً فاکتور از پیش‌فاکتور) تا تأیید این فرایند بسته باشد.</summary>
    public bool Gate { get; set; }
    public int LastKey { get; set; }

    public ProcessNode? Find(string? key) => key is null ? null : Nodes.FirstOrDefault(n => n.Key == key);

    public string ToJson() => FormJson.Write(this);

    public static ProcessDefinition Parse(string json) => FormJson.Read<ProcessDefinition>(json);

    public ProcessNode Add(NodeKind kind, string title, Action<ProcessNode>? set = null)
    {
        var n = new ProcessNode { Key = $"N{++LastKey}", Kind = kind, Title = title };
        if (kind == NodeKind.Task) n.Assignee = new AssigneeRule();
        if (kind == NodeKind.End) n.Result = OutcomeStyle.Approve;
        if (kind == NodeKind.Wait) (n.Wait, n.WaitHours) = (WaitMode.Duration, 24);
        set?.Invoke(n);
        Nodes.Add(n);
        First ??= n.Key;
        return n;
    }

    public FormField AddField(FieldType type, string title)
    {
        var f = Form.Add(type, title);
        f.Key = $"P{f.Key}";
        return f;
    }

    /// <summary>فیلدهای فرم موضوع و فیلدهای فرایند با هم؛ شرط‌ها، متن‌ها و مقدارها همه را می‌بینند.</summary>
    public FormDefinition Merge(FormDefinition subject)
    {
        if (Form.Fields.Count == 0) return subject;
        return new FormDefinition { Fields = [.. subject.Fields, .. Form.Fields], Rules = subject.Rules, LastKey = subject.LastKey, Calendar = subject.Calendar };
    }

    /// <summary>حذف مرحله: خط‌هایی که به آن می‌رسید به مرحله بعدش وصل می‌شوند.</summary>
    public void Remove(ProcessNode node)
    {
        var next = node.Links().Select(l => l.To).FirstOrDefault(t => t is not null && t != node.Key);
        Nodes.Remove(node);
        foreach (var n in Nodes) n.Relink(node.Key, next);
        if (First == node.Key) First = next;
    }

    /// <summary>مرحله‌هایی که از این مرحله می‌شود به آن‌ها رسید (خودش فقط اگر حلقه باشد).</summary>
    public HashSet<string> Reachable(string from)
    {
        var seen = new HashSet<string>();
        var queue = new Queue<string>([from]);
        while (queue.TryDequeue(out var key))
            foreach (var (_, to) in Find(key)?.Links() ?? [])
                if (to is not null && seen.Add(to)) queue.Enqueue(to);
        return seen;
    }

    /// <summary>ایرادهایی که جلوی انتشار را می‌گیرند؛ کلید مرحله همراهش است تا در نقشه نشان داده شود.</summary>
    /// <param name="subject">فیلدهای فرمی که فرایند رویش است.</param>
    public List<(string? Node, string Text)> Errors(FormDefinition subject)
    {
        var def = Merge(subject);
        var errors = new List<(string?, string)>();
        if (Find(First) is null) errors.Add((null, "فرایند هنوز مرحله‌ای ندارد."));
        if (Nodes.Count > MaxNodes) errors.Add((null, $"فرایند حداکثر {MaxNodes} مرحله دارد."));
        if (StartWhen is not null) errors.AddRange(StartWhen.Errors(def, null).Select(e => ((string?)null, $"شرط شروع: {e}")));
        if (Owners.Count == 0) errors.Add((null, "مسئول فرایند مشخص نشده است؛ کاری که مسئولش پیدا نشود به او می‌رسد."));
        if (Form.Fields.Count > 0) errors.AddRange(Form.Errors().Select(e => ((string?)null, $"اطلاعات فرایند: {e}")));
        var reach = First is null ? [] : Reachable(First).Append(First).ToHashSet();
        foreach (var n in Nodes)
        {
            void Add(string text) => errors.Add((n.Key, $"«{(string.IsNullOrWhiteSpace(n.Title) ? n.Key : n.Title)}»: {text}"));
            if (string.IsNullOrWhiteSpace(n.Title)) Add("عنوان ندارد.");
            if (!reach.Contains(n.Key)) Add("هیچ مسیری به این مرحله نمی‌رسد؛ وصلش کنید یا حذف کنید.");
            foreach (var (label, to) in n.Links())
                if (to is not null && Find(to) is null) Add($"مقصد «{label ?? "بعدی"}» دیگر نیست.");
                else if (to == n.Key) Add("به خودش وصل است.");
            switch (n.Kind)
            {
                case NodeKind.Task:
                    foreach (var e in n.Assignee?.Errors(def, this) ?? ["مسئول ندارد."]) Add(e);
                    if (n.Outcomes.Count == 0) Add("حداقل یک تصمیم (دکمه) لازم دارد.");
                    if (n.Outcomes.Any(o => string.IsNullOrWhiteSpace(o.Title))) Add("یکی از تصمیم‌ها عنوان ندارد.");
                    if (n.Outcomes.GroupBy(o => o.Title.Trim()).Any(g => g.Count() > 1)) Add("دو تصمیم هم‌نام دارد.");
                    if (n.Mode != TaskMode.Any && n.Outcomes.All(o => o.Style != OutcomeStyle.Approve)) Add("وقتی چند نفر باید تأیید کنند، یکی از تصمیم‌ها باید از نوع تأیید باشد.");
                    if (n.OnDue != OnDueAction.None && n.DueHours is null or <= 0) Add("مهلت مشخص نشده است.");
                    if (n.OnDue == OnDueAction.Decide && n.Outcomes.All(o => o.Key != n.DueOutcome)) Add("تصمیم خودکارِ بعد از مهلت انتخاب نشده است.");
                    foreach (var key in n.Fields.Keys.Where(k => def.Fields.All(f => f.Key != k))) Add("فیلدی که برای این مرحله باز شده دیگر نیست.");
                    break;
                case NodeKind.Condition:
                    if (n.Branches.Count == 0) Add("هیچ شرطی ندارد.");
                    foreach (var b in n.Branches)
                        if (b.When is null or { IsEmpty: true }) Add($"شاخه «{b.Title}» شرط ندارد.");
                        else foreach (var e in b.When.Errors(def, null)) Add($"شاخه «{b.Title}»: {e}");
                    break;
                case NodeKind.Fork:
                    if (n.Branches.Count(b => b.Next is not null) < 2) Add("حداقل دو مسیر لازم دارد.");
                    foreach (var b in n.Branches.Where(b => b.When is { IsEmpty: false })) foreach (var e in b.When!.Errors(def, null)) Add($"مسیر «{b.Title}»: {e}");
                    break;
                case NodeKind.Action:
                    if (n.Steps.Count == 0) Add("کاری برای انجام ندارد.");
                    for (var i = 0; i < n.Steps.Count; i++)
                    {
                        var s = n.Steps[i];
                        if (s.NeedsUser) Add($"کار {i + 1}: «{ActionStep.TitleOf(s.Kind)}» به کاربر پشت صفحه نیاز دارد و در مرحله خودکار نمی‌آید.");
                        foreach (var e in s.Errors(def, null)) Add($"کار {i + 1} ({ActionStep.TitleOf(s.Kind)}): {e}");
                    }
                    break;
                case NodeKind.SubProcess:
                    if (n.Steps.Count != 1 || n.Steps[0].Kind != StepKind.CreateRecord) Add("فرمی که باید ساخته شود مشخص نشده است.");
                    else foreach (var e in n.Steps[0].Errors(def, null)) Add(e);
                    break;
                case NodeKind.Wait:
                    if (n.Wait == WaitMode.Duration && n.WaitHours is null or <= 0) Add("مدت انتظار مشخص نشده است.");
                    if (n.Wait == WaitMode.UntilDate && def.Fields.FirstOrDefault(f => f.Key == n.WaitField)?.Type != FieldType.Date) Add("فیلد تاریخ انتظار انتخاب نشده است.");
                    if (n.Wait == WaitMode.UntilTrue && n.Until is null or { IsEmpty: true }) Add("شرط پایان انتظار خالی است.");
                    if (n.Until is not null) foreach (var e in n.Until.Errors(def, null)) Add(e);
                    break;
            }
        }
        // حلقه‌ای که هیچ آدمی یا انتظاری در آن نیست هرگز تمام نمی‌شود
        foreach (var n in Nodes.Where(n => n.Kind is NodeKind.Condition or NodeKind.Action or NodeKind.Fork or NodeKind.Join))
            if (LoopsWithoutPause(n.Key)) { errors.Add((n.Key, $"«{n.Title}»: این مسیر دور می‌زند بی‌آنکه منتظر کسی بماند.")); break; }
        return errors.Distinct().ToList();
    }

    private bool LoopsWithoutPause(string start)
    {
        var seen = new HashSet<string>();
        var queue = new Queue<string>([start]);
        while (queue.TryDequeue(out var key))
            foreach (var (_, to) in Find(key)?.Links() ?? [])
            {
                if (to == start) return true;
                if (to is not null && Find(to) is { Kind: NodeKind.Condition or NodeKind.Action or NodeKind.Fork or NodeKind.Join } && seen.Add(to)) queue.Enqueue(to);
            }
        return false;
    }

    public void Normalize()
    {
        Form.Normalize();
        StartTitle = PersianText.NormalizeOrNull(StartTitle);
        foreach (var n in Nodes)
        {
            n.Title = PersianText.NormalizeOrNull(n.Title) ?? "";
            n.Help = PersianText.NormalizeOrNull(n.Help);
            if (n.Kind == NodeKind.Task) for (var i = 0; i < n.Outcomes.Count; i++) if (n.Outcomes[i].Key.Length == 0) n.Outcomes[i].Key = NextOutcome(n);
            foreach (var o in n.Outcomes) o.Title = PersianText.NormalizeOrNull(o.Title) ?? "";
            foreach (var b in n.Branches) b.Title = PersianText.NormalizeOrNull(b.Title) ?? "";
            foreach (var key in n.Fields.Where(f => f.Value == FieldAccess.Read).Select(f => f.Key).ToList()) n.Fields.Remove(key);
        }
    }

    public static string NextOutcome(ProcessNode n) => $"O{n.Outcomes.Select(o => o.Key.Length > 1 && int.TryParse(o.Key[1..], out var x) ? x : 0).DefaultIfEmpty(0).Max() + 1}";

    public static NodeOutcome Outcome(ProcessNode n, string title, OutcomeStyle style, string? next, bool note = false)
    {
        var o = new NodeOutcome { Key = NextOutcome(n), Title = title, Style = style, Next = next, NoteRequired = note };
        n.Outcomes.Add(o);
        return o;
    }
}
