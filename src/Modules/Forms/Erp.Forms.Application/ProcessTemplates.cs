using Erp.Forms.Domain;

namespace Erp.Forms.Application;

/// <summary>فرایندهای آماده؛ از روی فیلدهای همان فرم ساخته می‌شوند (مثلاً سقف روی اولین فیلد مبلغ) و بعد مثل هر فرایندی قابل تغییرند.</summary>
public static class ProcessTemplates
{
    /// <param name="NeedsAmount">فقط برای فرمی که فیلد مبلغ دارد.</param>
    public sealed record Template(string Key, string Title, string Description, bool NeedsAmount = false);

    public static readonly IReadOnlyList<Template> All =
    [
        new("manager", "تأیید مدیر مستقیم", "مدیر درخواست‌کننده در چارت تأیید، رد یا برای اصلاح برمی‌گرداند."),
        new("amount", "تأیید بر اساس مبلغ", "مدیر مستقیم، و اگر مبلغ از سقف بیشتر بود یک پله بالاتر هم.", true),
        new("chain", "تأیید پله به پله تا بالا", "همه مدیران چارت به نوبت، تا سه پله."),
        new("check", "بررسی و بعد تأیید", "اول یک نفر بررسی و نظرش را ثبت می‌کند، بعد مدیر تصمیم می‌گیرد؛ با مهلت و ارجاع به مدیر بالاتر."),
        new("parallel", "نظر هم‌زمان چند نفر", "دو نفر هم‌زمان نظر می‌دهند و بعد از هر دو، مدیر تصمیم نهایی می‌گیرد."),
    ];

    public static FormField? AmountOf(FormDefinition form) => form.Fields.FirstOrDefault(f => f.Type == FieldType.Amount) ?? form.Fields.FirstOrDefault(f => f.Type == FieldType.Computed);

    public static ProcessDefinition Build(string key, FormDefinition form)
    {
        var p = new ProcessDefinition { StartTitle = "ارسال برای تأیید" };
        ProcessNode Approval(string title, AssigneeRule who, Action<ProcessNode>? set = null) => p.Add(NodeKind.Task, title, n => { n.Assignee = who; set?.Invoke(n); });

        // همه الگوها همین سه پایان را دارند: تأیید، رد، و برگشت برای اصلاح
        (ProcessNode Approved, ProcessNode Rejected, ProcessNode Fix) Ends(string backTo)
        {
            var approved = p.Add(NodeKind.End, "تأیید شد", n => n.Result = OutcomeStyle.Approve);
            var rejected = p.Add(NodeKind.End, "رد شد", n => n.Result = OutcomeStyle.Reject);
            var fix = Approval("اصلاح درخواست", new AssigneeRule { Kind = AssigneeKind.Requester }, n =>
            {
                (n.EditAll, n.NoDelegate, n.Help) = (true, true, "توضیح برگشت را در سرگذشت ببینید، فرم را اصلاح کنید و دوباره بفرستید.");
                ProcessDefinition.Outcome(n, "اصلاح شد، دوباره بفرست", OutcomeStyle.Approve, backTo);
                ProcessDefinition.Outcome(n, "انصراف از درخواست", OutcomeStyle.Reject, rejected.Key);
            });
            return (approved, rejected, fix);
        }

        void Decide(ProcessNode n, string next, ProcessNode rejected, ProcessNode fix)
        {
            ProcessDefinition.Outcome(n, "تأیید", OutcomeStyle.Approve, next);
            ProcessDefinition.Outcome(n, "برگشت برای اصلاح", OutcomeStyle.Return, fix.Key, note: true);
            ProcessDefinition.Outcome(n, "رد", OutcomeStyle.Reject, rejected.Key, note: true);
        }

        switch (key)
        {
            case "manager":
            {
                var manager = Approval("تأیید مدیر", new AssigneeRule { Kind = AssigneeKind.Manager, Levels = 1 });
                var (approved, rejected, fix) = Ends(manager.Key);
                Decide(manager, approved.Key, rejected, fix);
                break;
            }
            case "amount":
            {
                var manager = Approval("تأیید مدیر مستقیم", new AssigneeRule { Kind = AssigneeKind.Manager, Levels = 1 });
                var limit = p.Add(NodeKind.Condition, "سقف مبلغ");
                var higher = Approval("تأیید مدیر بالاتر", new AssigneeRule { Kind = AssigneeKind.Manager, Levels = 2 }, n => n.SkipIfRepeated = true);
                var (approved, rejected, fix) = Ends(manager.Key);
                Decide(manager, limit.Key, rejected, fix);
                Decide(higher, approved.Key, rejected, fix);
                limit.Branches.Add(new NodeBranch
                {
                    Title = "بیش از سقف", Next = higher.Key,
                    When = AmountOf(form) is { } amount ? new Condition { Clauses = [new ConditionClause { Key = amount.Key, Op = ConditionOp.Greater, Value = new FieldValue { Number = 500_000_000 } }] } : new Condition(),
                });
                limit.Next = approved.Key;
                break;
            }
            case "chain":
            {
                var chain = Approval("تأیید مدیران", new AssigneeRule { Kind = AssigneeKind.ManagerChain, Levels = 3 });
                var (approved, rejected, fix) = Ends(chain.Key);
                Decide(chain, approved.Key, rejected, fix);
                break;
            }
            case "check":
            {
                var review = p.AddField(FieldType.LongText, "نظر کارشناسی");
                var check = Approval("بررسی کارشناس", new AssigneeRule { Kind = AssigneeKind.User }, n =>
                    (n.Help, n.DueHours, n.OnDue, n.Fields) = ("فرم را بررسی کنید و نظرتان را بنویسید.", 48, OnDueAction.Escalate, new() { [review.Key] = FieldAccess.Required }));
                var manager = Approval("تصمیم مدیر", new AssigneeRule { Kind = AssigneeKind.Manager, Levels = 1 }, n => (n.DueHours, n.OnDue) = (48, OnDueAction.Escalate));
                var (approved, rejected, fix) = Ends(check.Key);
                ProcessDefinition.Outcome(check, "بررسی شد", OutcomeStyle.Approve, manager.Key);
                ProcessDefinition.Outcome(check, "برگشت برای اصلاح", OutcomeStyle.Return, fix.Key, note: true);
                Decide(manager, approved.Key, rejected, fix);
                break;
            }
            case "parallel":
            {
                var (first, second) = (p.AddField(FieldType.LongText, "نظر نفر اول"), p.AddField(FieldType.LongText, "نظر نفر دوم"));
                var fork = p.Add(NodeKind.Fork, "گرفتن نظر");
                var a = Approval("نظر نفر اول", new AssigneeRule { Kind = AssigneeKind.User }, n => n.Fields = new() { [first.Key] = FieldAccess.Required });
                var b = Approval("نظر نفر دوم", new AssigneeRule { Kind = AssigneeKind.User }, n => n.Fields = new() { [second.Key] = FieldAccess.Required });
                var join = p.Add(NodeKind.Join, "رسیدن هر دو نظر");
                var manager = Approval("تصمیم مدیر", new AssigneeRule { Kind = AssigneeKind.Manager, Levels = 1 });
                var (approved, rejected, fix) = Ends(fork.Key);
                fork.Branches.AddRange([new NodeBranch { Title = "نفر اول", Next = a.Key }, new NodeBranch { Title = "نفر دوم", Next = b.Key }]);
                foreach (var n in new[] { a, b }) ProcessDefinition.Outcome(n, "نظرم را ثبت کردم", OutcomeStyle.Approve, join.Key);
                join.Next = manager.Key;
                Decide(manager, approved.Key, rejected, fix);
                break;
            }
        }
        return p;
    }
}
