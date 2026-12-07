namespace VeloTime.Ui.Tokens;

/// <summary>
/// One colour scheme of the "Track lines" palette. Each value is also a CSS custom property in
/// wwwroot/velotime-tokens.css (named in the comment); a test keeps the two identical, so a host that themes a
/// component library (MudBlazor in WebUI) from these values matches pages styled with the CSS tokens.
/// </summary>
public sealed record VeloTimeScheme
{
    /// <summary>--vt-primary: links, active navigation, primary buttons.</summary>
    public required string Primary { get; init; }
    /// <summary>--vt-on-primary: text on <see cref="Primary"/>.</summary>
    public required string OnPrimary { get; init; }
    /// <summary>--vt-secondary.</summary>
    public required string Secondary { get; init; }
    /// <summary>--vt-tertiary.</summary>
    public required string Tertiary { get; init; }
    /// <summary>--vt-info.</summary>
    public required string Info { get; init; }
    /// <summary>--vt-success.</summary>
    public required string Success { get; init; }
    /// <summary>--vt-warning.</summary>
    public required string Warning { get; init; }
    /// <summary>--vt-error.</summary>
    public required string Error { get; init; }
    /// <summary>--vt-bg: page background.</summary>
    public required string Background { get; init; }
    /// <summary>--vt-bg-gray: table headers, image wells.</summary>
    public required string BackgroundGray { get; init; }
    /// <summary>--vt-surface: cards, sections, drawers.</summary>
    public required string Surface { get; init; }
    /// <summary>--vt-text.</summary>
    public required string Text { get; init; }
    /// <summary>--vt-text-muted: secondary text, labels.</summary>
    public required string TextMuted { get; init; }
    /// <summary>--vt-text-disabled.</summary>
    public required string TextDisabled { get; init; }
    /// <summary>--vt-icon: default action and drawer icon colour.</summary>
    public required string Icon { get; init; }
    /// <summary>--vt-line: borders, rules, dividers.</summary>
    public required string Line { get; init; }
    /// <summary>--vt-hover: row and button hover tint.</summary>
    public required string Hover { get; init; }
    /// <summary>--vt-row-hover: table row hover.</summary>
    public required string RowHover { get; init; }
    /// <summary>--vt-appbar: app bar background.</summary>
    public required string Appbar { get; init; }
    /// <summary>--vt-on-appbar: app bar text.</summary>
    public required string OnAppbar { get; init; }
}

/// <summary>"Track lines": velodrome markings (stayers' line blue, sprinter's line red, côte d'azur cyan, timber).</summary>
public static class VeloTimePalette
{
    /// <summary>--vt-track-blue: the stayers' line.</summary>
    public const string TrackBlue = "#1F4FE0";
    /// <summary>--vt-sprint-red: the sprinter's line.</summary>
    public const string SprintRed = "#E5322D";
    /// <summary>--vt-azure: the côte d'azur.</summary>
    public const string Azure = "#12A5D6";
    /// <summary>--vt-timber: the track boards.</summary>
    public const string Timber = "#C98A4B";
    /// <summary>--vt-ink: dark panels (app bar, hero).</summary>
    public const string Ink = "#111827";

    /// <summary>Body text font stack (--vt-font-body).</summary>
    public static readonly IReadOnlyList<string> BodyFont = ["Inter", "system-ui", "-apple-system", "Segoe UI", "Roboto", "sans-serif"];
    /// <summary>Display font stack for titles and large figures (--vt-font-display).</summary>
    public static readonly IReadOnlyList<string> DisplayFont = ["Barlow Semi Condensed", "Arial Narrow", "Roboto Condensed", "sans-serif"];

    public static VeloTimeScheme Light { get; } = new()
    {
        Primary = TrackBlue,
        OnPrimary = "#FFFFFF",
        Secondary = SprintRed,
        Tertiary = Azure,
        Info = Azure,
        Success = "#16A34A",
        Warning = "#D97706",
        Error = "#DC2626",
        Background = "#F6F7FB",
        BackgroundGray = "#F5F5F5",
        Surface = "#FFFFFF",
        Text = Ink,
        TextMuted = "#5B6475",
        TextDisabled = "#00000060",
        Icon = "#5B6475",
        Line = "#E3E6EF",
        Hover = "#5B64750F",
        RowHover = "#EEF2FD",
        Appbar = Ink,
        OnAppbar = "#FFFFFF",
    };

    public static VeloTimeScheme Dark { get; } = new()
    {
        Primary = "#6C8CFF",
        OnPrimary = "#FFFFFF",
        Secondary = "#FF6A5C",
        Tertiary = "#4CC9F0",
        Info = "#4CC9F0",
        Success = "#4ADE80",
        Warning = "#FBBF24",
        Error = "#F87171",
        Background = "#0B1020",
        BackgroundGray = "#27272F",
        Surface = "#141A2E",
        Text = "#E6E9F2",
        TextMuted = "#9AA3B8",
        TextDisabled = "#FFFFFF33",
        Icon = "#9AA3B8",
        Line = "#252D45",
        Hover = "#9AA3B80F",
        RowHover = "#1B2340",
        Appbar = "#141A2E",
        OnAppbar = "#FFFFFF",
    };

    /// <summary>--vt-ice: the skating oval's ice (docs/multi-sport-plan.md, decision 15).</summary>
    public const string Ice = "#0B6FA4";
    /// <summary>--vt-glacier: the oval's lane lines.</summary>
    public const string Glacier = "#00A6C7";
    /// <summary>--vt-frost: the rink boards.</summary>
    public const string Frost = "#7C8CF8";

    /// <summary>Light scheme of skating hosts (skati.me): the same layout, an ice palette.</summary>
    public static VeloTimeScheme IceLight { get; } = Light with
    {
        Primary = Ice,
        Secondary = Glacier,
        Tertiary = Frost,
        Info = Glacier,
        Background = "#F2F7FA",
        RowHover = "#E4F1F8",
        Line = "#DCE8EF",
        Appbar = "#0A2233",
    };

    /// <summary>Dark scheme of skating hosts.</summary>
    public static VeloTimeScheme IceDark { get; } = Dark with
    {
        Primary = "#4FC3F0",
        OnPrimary = "#06202E",
        Secondary = "#7FE0F2",
        Tertiary = "#A9B4FF",
        Info = "#7FE0F2",
        Background = "#071722",
        Surface = "#0E2333",
        Line = "#1D3A4E",
        RowHover = "#12304A",
        Appbar = "#0E2333",
    };
}
