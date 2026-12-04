using System.Globalization;

namespace VeloTime.WebUI.Mud.Client.Components.Displays;

/// <summary>A screen resolution for the admin preview. Only the aspect ratio matters: the frame sizes in container units.</summary>
public sealed record DisplayPreviewPreset(string Key, int Width, int Height)
{
    public bool IsPortrait => Height > Width;

    /// <summary>The value of the <c>--vt-display-aspect</c> custom property, e.g. <c>1920 / 1080</c>.</summary>
    public string Aspect => AspectOf(Width, Height);

    public static string AspectOf(int width, int height) =>
        string.Create(CultureInfo.InvariantCulture, $"{Clamp(width)} / {Clamp(height)}");

    /// <summary>Custom sizes are kept within 100–16384 px, so the box never collapses.</summary>
    public static int Clamp(int pixels) => Math.Clamp(pixels, MinimumPixels, MaximumPixels);

    public const int MinimumPixels = 100;
    public const int MaximumPixels = 16_384;
    public const string CustomKey = "custom";

    /// <summary>The plan's presets, default first.</summary>
    public static readonly IReadOnlyList<DisplayPreviewPreset> All =
    [
        new("1920x1080", 1920, 1080),
        new("1280x720", 1280, 720),
        new("1366x768", 1366, 768),
        new("3840x2160", 3840, 2160),
        new("1080x1920", 1080, 1920),
        new("1024x768", 1024, 768)
    ];

    public static DisplayPreviewPreset Default => All[0];

    public static DisplayPreviewPreset? Find(string? key) => All.FirstOrDefault(preset => preset.Key == key);
}
