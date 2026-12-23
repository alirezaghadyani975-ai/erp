using Erp.Api.Components.Shared.Tabs;
using Erp.BaseData.Application.Users;

namespace Erp.Api.Components.Shared.Forms;

/// <summary>
/// ذخیره و پاک کردن پیش‌نویس فرم‌های این اتصال، پشت سر هم. پیش‌نویس وقتی پاک می‌شود که تب از «ذخیره‌نشده» بیرون بیاید
/// (ذخیره، انصراف، بستن تب)؛ با قطع اتصال کاربر چیزی صدا نمی‌شود و پیش‌نویس می‌ماند.
/// </summary>
public sealed class FormDrafts : IDisposable
{
    private readonly Backend _backend;
    private readonly TabService _tabs;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _saved = [];

    public FormDrafts(Backend backend, TabService tabs)
    {
        (_backend, _tabs) = (backend, tabs);
        _tabs.DirtyChanged += OnDirtyChanged;
    }

    /// <summary>کلید پیش‌نویس = آدرس فرم بدون پارامترها.</summary>
    public static string KeyOf(string? tabKey) => (tabKey ?? "").Split('?')[0];

    public Task<UserStateDto?> GetAsync(string key) => Queue(async () =>
    {
        var draft = (await _backend.Run<UserStateService, UserStateDto?>(s => s.GetAsync(UserStateKind.Draft, key, default))).Value;
        if (draft is not null) _saved.Add(key);
        return draft;
    });

    /// <summary>اگر فرم در همین فاصله ذخیره یا بسته شده باشد، چیزی نوشته نمی‌شود.</summary>
    public Task<bool> SaveAsync(string tabKey, string title, string payload) => Queue(async () =>
    {
        if (!_tabs.IsDirty(tabKey)) return false;
        var key = KeyOf(tabKey);
        _saved.Add(key);
        return (await _backend.Run<UserStateService>(s => s.SaveAsync(UserStateKind.Draft, key, title, payload, default))).Success;
    });

    public Task DeleteAsync(string key) => Queue(async () =>
    {
        if (_saved.Remove(key)) await _backend.Run<UserStateService>(s => s.DeleteAsync(UserStateKind.Draft, key, default));
        return true;
    });

    private void OnDirtyChanged(string tabKey, bool dirty)
    {
        if (!dirty) _ = DeleteAsync(KeyOf(tabKey));
    }

    private async Task<T> Queue<T>(Func<Task<T>> work)
    {
        await _gate.WaitAsync();
        try { return await work(); }
        finally { _gate.Release(); }
    }

    public void Dispose() => _tabs.DirtyChanged -= OnDirtyChanged;
}
