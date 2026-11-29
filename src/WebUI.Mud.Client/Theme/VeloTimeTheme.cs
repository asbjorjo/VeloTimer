using MudBlazor;

namespace VeloTime.WebUI.Mud.Client.Theme;

/// <summary>
/// "Track lines" theme: colours from velodrome markings (stayers' line blue, sprinter's line red,
/// côte d'azur cyan, timber) with separate status colours. Fonts are self-hosted in WebUI.Mud/wwwroot/fonts.
/// </summary>
public static class VeloTimeTheme
{
    private static readonly string[] Body = ["Inter", "system-ui", "-apple-system", "Segoe UI", "Roboto", "sans-serif"];
    private static readonly string[] Display = ["Barlow Semi Condensed", "Arial Narrow", "Roboto Condensed", "sans-serif"];

    public static MudTheme Theme { get; } = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#1F4FE0",
            Secondary = "#E5322D",
            Tertiary = "#12A5D6",
            Info = "#12A5D6",
            Success = "#16A34A",
            Warning = "#D97706",
            Error = "#DC2626",
            Dark = "#111827",
            AppbarBackground = "#111827",
            AppbarText = "#FFFFFF",
            Background = "#F6F7FB",
            Surface = "#FFFFFF",
            DrawerBackground = "#FFFFFF",
            DrawerText = "#111827",
            DrawerIcon = "#5B6475",
            TextPrimary = "#111827",
            TextSecondary = "#5B6475",
            ActionDefault = "#5B6475",
            LinesDefault = "#E3E6EF",
            TableLines = "#E3E6EF",
            Divider = "#E3E6EF",
            TableHover = "#EEF2FD",
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#6C8CFF",
            Secondary = "#FF6A5C",
            Tertiary = "#4CC9F0",
            Info = "#4CC9F0",
            Success = "#4ADE80",
            Warning = "#FBBF24",
            Error = "#F87171",
            AppbarBackground = "#141A2E",
            AppbarText = "#FFFFFF",
            Background = "#0B1020",
            Surface = "#141A2E",
            DrawerBackground = "#141A2E",
            DrawerText = "#E6E9F2",
            DrawerIcon = "#9AA3B8",
            TextPrimary = "#E6E9F2",
            TextSecondary = "#9AA3B8",
            ActionDefault = "#9AA3B8",
            LinesDefault = "#252D45",
            TableLines = "#252D45",
            Divider = "#252D45",
            TableHover = "#1B2340",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = Body, FontSize = ".9375rem", LineHeight = "1.5" },
            H1 = new H1Typography { FontFamily = Display, FontWeight = "700", FontSize = "3.5rem", LineHeight = "1.05", LetterSpacing = "-.01em" },
            H2 = new H2Typography { FontFamily = Display, FontWeight = "700", FontSize = "2.75rem", LineHeight = "1.1", LetterSpacing = "-.01em" },
            H3 = new H3Typography { FontFamily = Display, FontWeight = "700", FontSize = "2.25rem", LineHeight = "1.15", LetterSpacing = "-.01em" },
            // Page titles use h4 or h5 today; both render as display titles until PageHeader unifies them.
            H4 = new H4Typography { FontFamily = Display, FontWeight = "700", FontSize = "2rem", LineHeight = "1.2", LetterSpacing = "-.01em" },
            H5 = new H5Typography { FontFamily = Display, FontWeight = "700", FontSize = "1.75rem", LineHeight = "1.2", LetterSpacing = "-.005em" },
            H6 = new H6Typography { FontFamily = Display, FontWeight = "600", FontSize = "1.375rem", LineHeight = "1.3" },
            Subtitle1 = new Subtitle1Typography { FontFamily = Body, FontWeight = "600", FontSize = "1rem" },
            Subtitle2 = new Subtitle2Typography { FontFamily = Body, FontWeight = "600", FontSize = ".875rem" },
            Button = new ButtonTypography { FontFamily = Body, FontWeight = "600", FontSize = ".875rem", TextTransform = "none", LetterSpacing = "0" },
            Overline = new OverlineTypography { FontFamily = Body, FontWeight = "600", FontSize = ".75rem", LetterSpacing = ".08em" },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "8px",
            AppbarHeight = "64px",
            DrawerWidthLeft = "248px",
        },
    };
}
