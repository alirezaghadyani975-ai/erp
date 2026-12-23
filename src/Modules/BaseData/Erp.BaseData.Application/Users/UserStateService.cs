using Erp.BaseData.Application.Abstractions;
using Erp.SharedKernel.Abstractions;

namespace Erp.BaseData.Application.Users;

public enum UserStateKind : byte
{
    /// <summary>ترجیح کاربر (فیلتر آخر گزارش، بستن راهنما، ...).</summary>
    Preference = 1,
    /// <summary>پیش‌نویس خودکار فرم ذخیره‌نشده.</summary>
    Draft = 2
}

/// <summary>یک وضعیت ذخیره‌شده کاربر (base.UserStates).</summary>
public sealed class UserStateDto
{
    public string StateKey { get; init; } = "";
    public string? Title { get; init; }
    public string Payload { get; init; } = "";
    /// <summary>زمان ذخیره (UTC).</summary>
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// ترجیح‌ها و پیش‌نویس‌های خود کاربر. مجوز جدا ندارد: همیشه فقط ردیف‌های کاربر جاری خوانده و نوشته می‌شود
/// و محتوایش همان چیزی است که خودش در فرم وارد کرده است.
/// </summary>
public class UserStateService(IBaseDataDbContext db, ICurrentUser user, TimeProvider clock)
{
    /// <summary>پیش‌نویسی که این همه روز دست نخورده، پاک می‌شود.</summary>
    public const int DraftDays = 30;

    public Task<UserStateDto?> GetAsync(UserStateKind kind, string key, CancellationToken ct) =>
        db.GetUserStateAsync(user.UserId, (byte)kind, key, ct);

    public Task SaveAsync(UserStateKind kind, string key, string? title, string payload, CancellationToken ct) =>
        db.SaveUserStateAsync(user.UserId, (byte)kind, key, title is { Length: > 200 } ? title[..200] : title, payload,
            clock.GetUtcNow().UtcDateTime, ct);

    public Task DeleteAsync(UserStateKind kind, string key, CancellationToken ct) =>
        db.DeleteUserStateAsync(user.UserId, (byte)kind, key, ct);

    /// <summary>پیش‌نویس‌های باز کاربر، تازه‌ترین اول.</summary>
    public async Task<List<UserStateDto>> DraftsAsync(CancellationToken ct)
    {
        await db.DeleteUserStatesBeforeAsync(user.UserId, (byte)UserStateKind.Draft, clock.GetUtcNow().UtcDateTime.AddDays(-DraftDays), ct);
        return await db.ListUserStatesAsync(user.UserId, (byte)UserStateKind.Draft, ct);
    }
}
