using System.Text.RegularExpressions;
using VeloTime.Ui.Tokens;
using VeloTime.WebUI.Mud.Client.Theme;

namespace VeloTime.Platform.Test;

/// <summary>
/// The design tokens exist twice: as CSS custom properties for plain web hosts and as <see cref="VeloTimePalette"/>
/// for the MudBlazor theme. These tests keep the two identical and keep WebUI's own CSS on the tokens.
/// </summary>
public sealed partial class DesignTokensTests
{
    private static readonly (string Property, Func<VeloTimeScheme, string> Value)[] SchemeTokens =
    [
        ("--vt-primary", s => s.Primary), ("--vt-on-primary", s => s.OnPrimary), ("--vt-secondary", s => s.Secondary),
        ("--vt-tertiary", s => s.Tertiary), ("--vt-info", s => s.Info), ("--vt-success", s => s.Success),
        ("--vt-warning", s => s.Warning), ("--vt-error", s => s.Error), ("--vt-bg", s => s.Background),
        ("--vt-bg-gray", s => s.BackgroundGray), ("--vt-surface", s => s.Surface), ("--vt-text", s => s.Text),
        ("--vt-text-muted", s => s.TextMuted), ("--vt-text-disabled", s => s.TextDisabled), ("--vt-icon", s => s.Icon),
        ("--vt-line", s => s.Line), ("--vt-hover", s => s.Hover), ("--vt-row-hover", s => s.RowHover),
        ("--vt-appbar", s => s.Appbar), ("--vt-on-appbar", s => s.OnAppbar),
    ];

    [Fact]
    public void TokenCss_SchemesMatchThePalette()
    {
        var css = Read("src", "Ui.Tokens", "wwwroot", "velotime-tokens.css");
        var light = Block(css, ":root, [data-vt-theme=\"light\"], .vt-theme-light {");
        var dark = Block(css, "[data-vt-theme=\"dark\"], .vt-theme-dark {");
        var browserDark = Block(css, ":root:not([data-vt-theme]) {");

        Assert.Equal(SchemeTokens.Length, light.Count);
        foreach (var (property, value) in SchemeTokens)
        {
            Assert.Equal(value(VeloTimePalette.Light), light[property], StringComparer.OrdinalIgnoreCase);
            Assert.Equal(value(VeloTimePalette.Dark), dark[property], StringComparer.OrdinalIgnoreCase);
        }
        Assert.Equal(dark, browserDark);
    }

    [Fact]
    public void TokenCss_IceSchemesMatchThePalette()
    {
        var css = Read("src", "Ui.Tokens", "wwwroot", "velotime-tokens.css");
        var light = Block(css, "[data-vt-sport=\"skating\"]:not([data-vt-theme=\"dark\"]) {");
        var dark = Block(css, "[data-vt-sport=\"skating\"][data-vt-theme=\"dark\"] {");
        var browserDark = Block(css, "[data-vt-sport=\"skating\"]:not([data-vt-theme]) {");

        // Only what the ice palette changes is overridden; every override matches the palette.
        foreach (var (property, value) in SchemeTokens)
        {
            if (value(VeloTimePalette.IceLight) != value(VeloTimePalette.Light))
                Assert.Equal(value(VeloTimePalette.IceLight), light[property], StringComparer.OrdinalIgnoreCase);
            if (value(VeloTimePalette.IceDark) != value(VeloTimePalette.Dark))
                Assert.Equal(value(VeloTimePalette.IceDark), dark[property], StringComparer.OrdinalIgnoreCase);
        }
        foreach (var (property, value) in light)
            Assert.Equal(SchemeTokens.Single(token => token.Property == property).Value(VeloTimePalette.IceLight), value, StringComparer.OrdinalIgnoreCase);
        foreach (var (property, value) in dark)
            Assert.Equal(SchemeTokens.Single(token => token.Property == property).Value(VeloTimePalette.IceDark), value, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(dark, browserDark);
        Assert.Equal(VeloTimePalette.IceLight.Primary, VeloTimeTheme.Skating.PaletteLight.Primary.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(VeloTimePalette.IceDark.Surface, VeloTimeTheme.Skating.PaletteDark.Surface.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex), StringComparer.OrdinalIgnoreCase);
        Assert.Same(VeloTimeTheme.Skating, VeloTimeTheme.For(VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating));
        Assert.Same(VeloTimeTheme.Theme, VeloTimeTheme.For(VeloTime.Module.Facilities.Interface.Sports.SportType.TrackCycling));
    }

    [Fact]
    public void TokenCss_BrandColoursAndFontsMatchThePalette()
    {
        var brand = Block(Read("src", "Ui.Tokens", "wwwroot", "velotime-tokens.css"), ":root {");

        Assert.Equal(VeloTimePalette.TrackBlue, brand["--vt-track-blue"]);
        Assert.Equal(VeloTimePalette.SprintRed, brand["--vt-sprint-red"]);
        Assert.Equal(VeloTimePalette.Azure, brand["--vt-azure"]);
        Assert.Equal(VeloTimePalette.Timber, brand["--vt-timber"]);
        Assert.Equal(VeloTimePalette.Ink, brand["--vt-ink"]);
        Assert.Equal(FontStack(VeloTimePalette.BodyFont), brand["--vt-font-body"]);
        Assert.Equal(FontStack(VeloTimePalette.DisplayFont), brand["--vt-font-display"]);
    }

    [Fact]
    public void MudTheme_IsBuiltFromThePalette()
    {
        var light = VeloTimeTheme.Theme.PaletteLight;
        var dark = VeloTimeTheme.Theme.PaletteDark;

        Assert.Equal(VeloTimePalette.Light.Primary, light.Primary.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(VeloTimePalette.Dark.Surface, dark.Surface.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(VeloTimePalette.Dark.Line, dark.LinesDefault.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex), StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("src", "WebUI.Mud", "wwwroot", "css", "velotime.css")]
    [InlineData("src", "Ui.Tokens", "wwwroot", "velotime-display.css")]
    [InlineData("src", "Ui.Tokens", "wwwroot", "velotime-tokens.css")]
    public void Stylesheets_UseTokensNotMudBlazorVariables(params string[] path)
    {
        Assert.DoesNotMatch(MudVariable(), Read(path));
    }

    private static string FontStack(IEnumerable<string> fonts) =>
        string.Join(", ", fonts.Select(font => font.Contains(' ') || font == "Inter" || font == "Segoe UI" ? $"\"{font}\"" : font));

    /// <summary>The custom properties declared in the first rule that starts with <paramref name="selector"/>.</summary>
    private static Dictionary<string, string> Block(string css, string selector)
    {
        var start = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing rule {selector}");
        start += selector.Length;
        var body = css[start..css.IndexOf('}', start)];
        return Declaration().Matches(body).ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value.Trim());
    }

    private static string Read(params string[] path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln")))
                return File.ReadAllText(Path.Combine([directory.FullName, .. path]));
        throw new InvalidOperationException("Could not locate the repository.");
    }

    [GeneratedRegex(@"(--vt-[a-z-]+)\s*:\s*([^;]+);")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"var\(--mud-")]
    private static partial Regex MudVariable();
}
