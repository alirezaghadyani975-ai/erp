using Erp.Api.Components.Shared.Tabs;
using System.Text.Json;

namespace Erp.Api.Components.Shared;

/// <summary>
/// آخرین فرم‌های ثبت‌شده‌ای که کاربر باز کرده (سند، فاکتور، شخص، ...)؛ در صفحه نخست و جستجوی سراسری خالی.
/// در ترجیح «/recent» همان کاربر می‌ماند و فقط عنوان تب را دارد؛ مجوز و محدوده داده با باز کردن خود فرم کنترل می‌شود.
/// </summary>
public sealed class RecentForms : IDisposable
{
    public sealed record Item(string Url, string Title);

    private const string PrefKey = "/recent";
    private const int Max = 12;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(3);

    private readonly TabService _tabs;
    private readonly UserPrefs _prefs;
    private List<Item>? _items;
    private Task? _loading;
    private CancellationTokenSource? _pending;

    public RecentForms(TabService tabs, UserPrefs prefs)
    {
        (_tabs, _prefs) = (tabs, prefs);
        tabs.Titled += OnTitled;
        tabs.Deleted += OnDeleted;
    }

    public async Task<IReadOnlyList<Item>> ListAsync()
    {
        await LoadAsync();
        // عنوان و مسیرِ فرمی که مجوزش از کاربر گرفته شده نشان داده نمی‌شود (کنترل صفحه در AppMenu)
        return _items!;
    }

    private Task LoadAsync() => _items is not null ? Task.CompletedTask : _loading ??= ReadAsync();

    private async Task ReadAsync()
    {
        var saved = new List<Item>();
        try { if (await _prefs.GetAsync(PrefKey) is { } json) saved = JsonSerializer.Deserialize<List<Item>>(json) ?? []; }
        catch (JsonException) { }
        _items = saved;
    }

    /// <summary>فقط صفحه یک رکورد (مسیری که به شناسه ختم می‌شود)، نه فهرست، فرم خالی یا صفحه چاپ.</summary>
    private static bool IsRecord(string key) =>
        !key.Contains('?') && !key.StartsWith("print/", StringComparison.Ordinal) && key.Split('/') is { Length: > 1 } parts && parts[^1].All(char.IsAsciiDigit) && parts[^1].Length > 0;

    private void OnTitled(string key, string title)
    {
        if (IsRecord(key)) _ = AddAsync("/" + key, title);
    }

    private async Task AddAsync(string url, string title)
    {
        await LoadAsync();
        if (_items is [{ } first, ..] && first.Url == url && first.Title == title) return;
        _items!.RemoveAll(i => i.Url == url);
        _items.Insert(0, new Item(url, title));
        if (_items.Count > Max) _items.RemoveRange(Max, _items.Count - Max);
        await SaveSoonAsync();
    }

    private void OnDeleted(string key) => _ = RemoveAsync("/" + key);

    private async Task RemoveAsync(string url)
    {
        await LoadAsync();
        if (_items!.RemoveAll(i => i.Url == url) > 0) await SaveSoonAsync();
    }

    /// <summary>عنوان فرم در چند مرحله کامل می‌شود؛ یک بار بعد از آرام شدن ذخیره می‌شود.</summary>
    private async Task SaveSoonAsync()
    {
        _pending?.Cancel();
        var mine = _pending = new CancellationTokenSource();
        try { await Task.Delay(SaveDelay, mine.Token); }
        catch (OperationCanceledException) { return; }
        await _prefs.SetAsync(PrefKey, JsonSerializer.Serialize(_items));
    }

    public void Dispose()
    {
        _tabs.Titled -= OnTitled;
        _tabs.Deleted -= OnDeleted;
        _pending?.Cancel();
    }
}
