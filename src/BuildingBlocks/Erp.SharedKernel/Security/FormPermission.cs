using System.Text.RegularExpressions;

namespace Erp.SharedKernel.Security;

/// <summary>
/// مجوز فرم‌هایی که خود شرکت با فرم‌ساز می‌سازد: ff.کد فرم.کار. این کلیدها در فهرست ثابت ماژول‌ها نیستند (هر شرکت فرم‌های خودش را دارد)
/// و کد فرم سراسری یکتاست، پس نقش مشترک بین شرکت‌ها فرم شرکت دیگری را باز نمی‌کند.
/// </summary>
public static partial class FormPermission
{
    public static readonly (string Action, string Title)[] Actions = [("view", "مشاهده"), ("create", "ایجاد"), ("edit", "اصلاح"), ("delete", "حذف")];

    [GeneratedRegex(@"^ff\.[a-z0-9]{1,20}\.(view|create|edit|delete)$")]
    private static partial Regex Pattern();

    public static bool IsKey(string key) => Pattern().IsMatch(key);

    public static string Of(string code, string action) => $"ff.{code}.{action}";
}
