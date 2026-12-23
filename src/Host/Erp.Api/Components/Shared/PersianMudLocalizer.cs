using Microsoft.Extensions.Localization;
using MudBlazor;

namespace Erp.Api.Components.Shared;

/// <summary>برچسب‌های فارسی دکمه‌های آماده MudBlazor (راهنمای موس و صفحه‌خوان)؛ کلیدی که اینجا نیست انگلیسی می‌ماند.</summary>
public sealed class PersianMudLocalizer : MudLocalizer
{
    private static readonly Dictionary<string, string> Texts = new()
    {
        ["MudTablePager_FirstPage"] = "صفحه اول", ["MudTablePager_LastPage"] = "صفحه آخر",
        ["MudTablePager_NextPage"] = "صفحه بعد", ["MudTablePager_PreviousPage"] = "صفحه قبل",
        ["MudPagination_FirstPage"] = "صفحه اول", ["MudPagination_LastPage"] = "صفحه آخر",
        ["MudPagination_NextPage"] = "صفحه بعد", ["MudPagination_PreviousPage"] = "صفحه قبل",
        ["MudPagination_PageIndex"] = "صفحه {0}", ["MudPagination_CurrentPage"] = "صفحه فعلی، {0}",
        ["MudAlert_Close"] = "بستن", ["MudChip_Close"] = "بستن", ["MudDialog_Close"] = "بستن", ["MudSnackbar_Close"] = "بستن",
        ["MudInput_Clear"] = "پاک کردن", ["MudInput_Increment"] = "افزایش", ["MudInput_Decrement"] = "کاهش",
        ["MudSelect_SelectAll"] = "انتخاب همه", ["MudTable_SelectRow"] = "انتخاب ردیف", ["MudTable_SelectAllRows"] = "انتخاب همه ردیف‌ها",
        ["MudTable_Loading"] = "در حال خواندن", ["MudTable_ExpandGroup"] = "باز کردن گروه", ["MudTable_CollapseGroup"] = "بستن گروه",
        ["MudTreeView_ExpandItem"] = "باز کردن", ["MudTreeView_CollapseItem"] = "بستن",
        ["MudNavGroup_ToggleExpand"] = "باز و بسته کردن {0}",
    };

    public override LocalizedString this[string key] =>
        Texts.TryGetValue(key, out var text) ? new(key, text) : new(key, key, resourceNotFound: true);

    public override LocalizedString this[string key, params object[] arguments] =>
        Texts.TryGetValue(key, out var text) ? new(key, string.Format(text, arguments)) : new(key, key, resourceNotFound: true);
}
