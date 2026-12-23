namespace Erp.SharedKernel.Security;

public enum RecordAction : byte
{
    View = 1,
    /// <summary>افزودن پیوست.</summary>
    Attach = 2,
    /// <summary>حذف پیوست.</summary>
    Detach = 3,
}

/// <summary>
/// دسترسی به یک رکورد با نام موجودیت (نام لاگ تغییرات، مثلاً Payment) و شناسه؛ برای امکانات مشترک فرم‌ها
/// (تاریخچه، پیوست). پیاده‌سازی در میزبان است، چون همه ماژول‌ها را می‌شناسد.
/// </summary>
public interface IRecordAccess
{
    /// <summary>
    /// مجوز فرم، محدوده داده و «فقط اسناد خودش» کنترل می‌شود. بدون اجازه <see cref="ForbiddenException"/>،
    /// رکورد حذف‌شده NotFoundException.
    /// </summary>
    Task DemandAsync(string entity, long id, RecordAction action, CancellationToken ct);
}
