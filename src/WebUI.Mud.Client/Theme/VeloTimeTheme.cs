using MudBlazor;
using VeloTime.Ui.Tokens;

namespace VeloTime.WebUI.Mud.Client.Theme;

/// <summary>
/// "Track lines" MudBlazor theme. Colours and font stacks come from <see cref="VeloTimePalette"/> in the design tokens
/// library (src/Ui.Tokens), which also ships them as CSS custom properties, so Mud components and the --vt-* styled
/// pages always agree.
/// </summary>
public static class VeloTimeTheme
{
    private static readonly string[] Body = [.. VeloTimePalette.BodyFont];
    private static readonly string[] Display = [.. VeloTimePalette.DisplayFont];

    public static MudTheme Theme { get; } = Build(VeloTimePalette.Light, VeloTimePalette.Dark);

    /// <summary>The ice palette of skating hosts (docs/multi-sport-plan.md, decision 15); type and shape are the same.</summary>
    public static MudTheme Skating { get; } = Build(VeloTimePalette.IceLight, VeloTimePalette.IceDark);

    /// <summary>The theme of a site sport: the ice palette for skating sports, track lines otherwise.</summary>
    public static MudTheme For(VeloTime.Module.Facilities.Interface.Sports.SportType sport) =>
        VeloTime.WebUI.Mud.Client.Services.SiteSport.IsSkating(sport) ? Skating : Theme;

    private static MudTheme Build(VeloTimeScheme light, VeloTimeScheme dark) => new()
    {
        PaletteLight = Apply(new PaletteLight { Dark = VeloTimePalette.Ink }, light),
        PaletteDark = Apply(new PaletteDark(), dark),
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

    private static T Apply<T>(T palette, VeloTimeScheme scheme) where T : Palette
    {
        palette.Primary = scheme.Primary;
        palette.PrimaryContrastText = scheme.OnPrimary;
        palette.Secondary = scheme.Secondary;
        palette.Tertiary = scheme.Tertiary;
        palette.Info = scheme.Info;
        palette.Success = scheme.Success;
        palette.Warning = scheme.Warning;
        palette.Error = scheme.Error;
        palette.AppbarBackground = scheme.Appbar;
        palette.AppbarText = scheme.OnAppbar;
        palette.Background = scheme.Background;
        palette.BackgroundGray = scheme.BackgroundGray;
        palette.Surface = scheme.Surface;
        palette.DrawerBackground = scheme.Surface;
        palette.DrawerText = scheme.Text;
        palette.DrawerIcon = scheme.Icon;
        palette.TextPrimary = scheme.Text;
        palette.TextSecondary = scheme.TextMuted;
        palette.TextDisabled = scheme.TextDisabled;
        palette.ActionDefault = scheme.Icon;
        palette.LinesDefault = scheme.Line;
        palette.TableLines = scheme.Line;
        palette.Divider = scheme.Line;
        palette.TableHover = scheme.RowHover;
        return palette;
    }
}
