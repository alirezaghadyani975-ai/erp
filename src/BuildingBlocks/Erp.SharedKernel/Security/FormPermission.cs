using System.Text.RegularExpressions;

namespace Erp.SharedKernel.Security;

/// <summary>
/// مجوز فرم‌ها و گزارش‌هایی که خود شرکت می‌سازد: ff.کد فرم.کار و rr.کد گزارش.view. این کلیدها در فهرست ثابت ماژول‌ها نیستند (هر شرکت فرم‌های خودش را دارد)
/// و کد فرم سراسری یکتاست، پس نقش مشترک بین شرکت‌ها فرم شرکت دیگری را باز نمی‌کند.
/// </summary>
public static partial class FormPermission
{
    public static readonly (string Action, string Title)[] Actions = [("view", "مشاهده"), ("create", "ایجاد"), ("edit", "اصلاح"), ("delete", "حذف")];

    [GeneratedRegex(@"^(ff\.[a-z0-9]{1,20}\.(view|create|edit|delete)|rr\.[a-z0-9]{1,20}\.view)$")]
    private static partial Regex Pattern();

    public static bool IsKey(string key) => Pattern().IsMatch(key);

    /// <summary>مجوز دیدن یک گزارش ساخته‌شده در گزارش‌ساز.</summary>
    public static string OfReport(string code) => $"rr.{code}.view";

    public static string Of(string code, string action) => $"ff.{code}.{action}";
}
