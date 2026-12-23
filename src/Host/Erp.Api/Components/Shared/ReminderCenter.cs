using System.Text.Json;
using Erp.Api.Infrastructure;
using Erp.SharedKernel.Reminders;

namespace Erp.Api.Components.Shared;

/// <summary>
/// یادآوری‌های کاربر در طول اتصال؛ زنگ نوار بالا و «کارهای مانده» صفحه نخست هر دو از همین می‌خوانند.
/// موضوع‌های خاموش و متن‌های دیده‌شده در ترجیح «/reminders» می‌ماند؛ یادآوری با عوض شدن متنش (مثلاً تعداد) دوباره تازه حساب می‌شود.
/// </summary>
public sealed class ReminderCenter(Backend backend, UserPrefs prefs)
{
    private const string PrefKey = "/reminders";

    private sealed class Saved { public List<string> Off { get; set; } = []; public List<string> Seen { get; set; } = []; }

    private Saved? _saved;
    private Task? _loading;
    private ReminderList _list = new([], []);

    public event Action? Changed;

    public IReadOnlyList<ReminderKind> Kinds => _list.Kinds;
    public List<Reminder> Items => _list.Items.Where(i => IsOn(i.Kind)).ToList();
    public bool IsOn(string kind) => _saved?.Off.Contains(kind) != true;
    public bool IsNew(Reminder r) => _saved?.Seen.Contains(r.Text) != true;
    public int NewCount => Items.Count(IsNew);

    /// <summary>خواندن دوباره از داده‌ها؛ دو درخواست هم‌زمان یکی می‌شود.</summary>
    public Task RefreshAsync() => _loading is { IsCompleted: false } running ? running : _loading = LoadAsync();

    private async Task LoadAsync()
    {
        if (_saved is null)
        {
            try { _saved = await prefs.GetAsync(PrefKey) is { } json ? JsonSerializer.Deserialize<Saved>(json) : null; }
            catch (JsonException) { }
            _saved ??= new();
        }
        var r = await backend.Run<ReminderService, ReminderList>(s => s.GetAsync(default));
        if (r.Success) _list = r.Value!;
        Changed?.Invoke();
    }

    /// <summary>همه یادآوری‌های فعلی دیده شد؛ متن‌های قدیمی که دیگر نیستند از ترجیح پاک می‌شوند.</summary>
    public async Task MarkSeenAsync()
    {
        if (_saved is null || NewCount == 0) return;
        _saved.Seen = _list.Items.Where(i => IsOn(i.Kind) || !IsNew(i)).Select(i => i.Text).ToList();
        await SaveAsync();
    }

    public async Task SetOnAsync(string kind, bool on)
    {
        if (_saved is null) return;
        _saved.Off.Remove(kind);
        if (!on) _saved.Off.Add(kind);
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        Changed?.Invoke();
        await prefs.SetAsync(PrefKey, JsonSerializer.Serialize(_saved));
    }
}
