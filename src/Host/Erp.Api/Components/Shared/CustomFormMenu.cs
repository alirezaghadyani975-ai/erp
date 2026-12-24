using Erp.Forms.Application;

namespace Erp.Api.Components.Shared;

/// <summary>فرم‌های منتشرشده شرکت که کاربر جاری می‌بیند، برای منو و جستجوی سراسری؛ در طول اتصال نگه داشته و بعد از انتشار تازه می‌شود.</summary>
public sealed class CustomFormMenu(Backend backend)
{
    private List<MenuFormDto>? _items;

    public event Action? Changed;

    public async Task<List<MenuFormDto>> ItemsAsync()
    {
        if (_items is not null) return _items;
        var r = await backend.Run<FormCatalogService, List<MenuFormDto>>(s => s.MenuAsync(default));
        return r.Success ? _items = r.Value! : [];
    }

    public async Task ReloadAsync()
    {
        _items = null;
        await ItemsAsync();
        Changed?.Invoke();
    }
}
