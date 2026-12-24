using Erp.Forms.Domain;
using MudBlazor;

namespace Erp.Api.Components.Pages.Forms;

/// <summary>گذاشتن مرحله تازه روی یک خط نقشه؛ From خالی = خط شروع.</summary>
public sealed record MapInsert(string? From, IReadOnlyList<int> Slots, string To, NodeKind Kind);

/// <summary>نشان، شرح کوتاه و رنگ مرحله‌ها و نتیجه‌ها.</summary>
public static class ProcessText
{
    public static readonly NodeKind[] Insertable = [NodeKind.Task, NodeKind.Condition, NodeKind.Action, NodeKind.Fork, NodeKind.Wait, NodeKind.SubProcess];

    public static string IconOf(NodeKind kind) => kind switch
    {
        NodeKind.Task => Icons.Material.Outlined.Person, NodeKind.Condition => Icons.Material.Outlined.CallSplit, NodeKind.Action => Icons.Material.Outlined.Bolt, NodeKind.Fork => Icons.Material.Outlined.AltRoute,
        NodeKind.Join => Icons.Material.Outlined.CallMerge, NodeKind.Wait => Icons.Material.Outlined.HourglassEmpty, NodeKind.SubProcess => Icons.Material.Outlined.AccountTree, _ => Icons.Material.Outlined.Flag,
    };

    public static string IconOf(ProcessNode n) => n.Kind == NodeKind.End ? n.Result switch { OutcomeStyle.Approve => Icons.Material.Outlined.CheckCircle, OutcomeStyle.Reject => Icons.Material.Outlined.Cancel, _ => Icons.Material.Outlined.Flag } : IconOf(n.Kind);

    /// <summary>یک سطر زیر عنوان مرحله در نقشه.</summary>
    public static string Detail(ProcessNode n, FormDefinition form, ProcessDefinition process) => n.Kind switch
    {
        NodeKind.Task => (n.Assignee?.Describe(form, process) ?? "؟") + (n.DueHours is int h ? $"، {Duration(h)}" : ""),
        NodeKind.Condition => n.Branches.Count == 1 ? n.Branches[0].When?.Describe(form) ?? "شرط ندارد" : $"{n.Branches.Count} شاخه",
        NodeKind.Action => n.Steps.Count == 0 ? "کاری ندارد" : string.Join("، ", n.Steps.Select(s => ActionStep.TitleOf(s.Kind)).Distinct()),
        NodeKind.Fork => $"{n.Branches.Count} مسیر با هم", NodeKind.Join => "تا همه برسند",
        NodeKind.Wait => n.Wait switch { WaitMode.Duration => Duration(n.WaitHours ?? 0), WaitMode.UntilDate => $"تا «{FormText.NameOf(n.WaitField, form)}»", _ => n.Until is null ? "تا شرط" : $"تا وقتی {n.Until.Describe(form)}" },
        NodeKind.SubProcess => "ساخت فرم و صبر تا پایانش",
        _ => n.Result switch { OutcomeStyle.Approve => "پایان با تأیید", OutcomeStyle.Reject => "پایان با رد", _ => "پایان" },
    };

    public static string Duration(int hours) => hours >= 24 && hours % 24 == 0 ? $"{hours / 24} روز" : $"{hours} ساعت";

    public static string TitleOf(OutcomeStyle s) => s switch { OutcomeStyle.Approve => "تأیید", OutcomeStyle.Reject => "رد", OutcomeStyle.Return => "برگشت", _ => "تصمیم دیگر" };

    public static Color ColorOf(OutcomeStyle s) => s switch { OutcomeStyle.Approve => Color.Primary, OutcomeStyle.Reject => Color.Error, OutcomeStyle.Return => Color.Warning, _ => Color.Default };

    public static Color ColorOf(ResultKind? r) => r switch { ResultKind.Approved => Color.Success, ResultKind.Rejected => Color.Error, _ => Color.Default };

    public static string TitleOf(TaskMode m) => m switch { TaskMode.All => "همه، هم‌زمان", TaskMode.Sequence => "همه، به نوبت", TaskMode.Majority => "بیش از نصف", _ => "هر کدام زودتر انجام داد" };
}
