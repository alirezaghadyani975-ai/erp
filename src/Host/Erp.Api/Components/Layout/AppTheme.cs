using MudBlazor;

namespace Erp.Api.Components.Layout;

/// <summary>
/// رنگ‌ها و قلم برنامه برای MudBlazor (روشن و تیره). بقیه ظاهر در wwwroot/css/design.css و فقط با همین متغیرهاست؛
/// رنگ ثابت در صفحه‌ها نوشته نشود. Secondary عمداً خاکستری است: متن‌های راهنما با Color.Secondary نوشته شده‌اند.
/// </summary>
public static class AppTheme
{
    private static readonly string[] Font = ["Vazirmatn", "Tahoma", "sans-serif"];

    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#17567D", PrimaryContrastText = "#FFFFFF",
            Secondary = "#52616D", SecondaryContrastText = "#FFFFFF",
            Info = "#1D66A8", Success = "#1A7446", Warning = "#8A5200", Error = "#B42318",
            Background = "#F8FAFB", BackgroundGray = "#EFF3F6", Surface = "#FFFFFF",
            AppbarBackground = "#E4EBF0", AppbarText = "#1C2A35", DrawerBackground = "#E4EBF0", DrawerText = "#1C2A35", DrawerIcon = "#52616D",
            TextPrimary = "#1C2A35", TextSecondary = "#52616D", TextDisabled = "#7B8893", ActionDefault = "#52616D", ActionDisabled = "#A3AEB7",
            ActionDisabledBackground = "#E7ECF0",
            LinesDefault = "#D8E0E6", LinesInputs = "#B4C0CA", TableLines = "#E3E9ED", Divider = "#D8E0E6",
            TableHover = "#EEF4F8", TableStriped = "#F8FAFB",
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#86BFE3", PrimaryContrastText = "#0A1D2A",
            Secondary = "#A2B1BD", SecondaryContrastText = "#10181E",
            Info = "#8DBDEB", InfoContrastText = "#0A1D2A", Success = "#75CB9B", SuccessContrastText = "#0A2014",
            Warning = "#E5B469", WarningContrastText = "#271A03", Error = "#F29A92", ErrorContrastText = "#2F0B08",
            Background = "#141B21", BackgroundGray = "#212B33", Surface = "#1A232A",
            AppbarBackground = "#0D1317", AppbarText = "#E2E9EE", DrawerBackground = "#0D1317", DrawerText = "#E2E9EE", DrawerIcon = "#A2B1BD",
            TextPrimary = "#E2E9EE", TextSecondary = "#A2B1BD", TextDisabled = "#7F8D98", ActionDefault = "#A2B1BD", ActionDisabled = "#566571",
            ActionDisabledBackground = "#26313A",
            LinesDefault = "#2E3B45", LinesInputs = "#4A5964", TableLines = "#28343D", Divider = "#2E3B45",
            TableHover = "#212D36", TableStriped = "#1D272F",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = Font, LetterSpacing = "normal" },
            H4 = new H4Typography { FontFamily = Font, FontSize = "1.45rem", FontWeight = "700", LetterSpacing = "normal" },
            H5 = new H5Typography { FontFamily = Font, FontSize = "1.2rem", FontWeight = "700", LetterSpacing = "normal" },
            H6 = new H6Typography { FontFamily = Font, FontSize = "1rem", FontWeight = "700", LetterSpacing = "normal" },
            Subtitle1 = new Subtitle1Typography { FontFamily = Font, FontSize = ".95rem", LetterSpacing = "normal" },
            Subtitle2 = new Subtitle2Typography { FontFamily = Font, FontSize = ".85rem", FontWeight = "600", LetterSpacing = "normal" },
            Body1 = new Body1Typography { FontFamily = Font, FontSize = ".9rem", LetterSpacing = "normal" },
            Body2 = new Body2Typography { FontFamily = Font, FontSize = ".85rem", LetterSpacing = "normal" },
            Caption = new CaptionTypography { FontFamily = Font, FontSize = ".77rem", LetterSpacing = "normal" },
            Button = new ButtonTypography { FontFamily = Font, FontSize = ".85rem", FontWeight = "600", TextTransform = "none", LetterSpacing = "normal" },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "6px", AppbarHeight = "64px", DrawerWidthLeft = "244px", DrawerWidthRight = "244px"
        }
    };
}
