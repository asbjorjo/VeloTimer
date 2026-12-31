namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Pacing figures as text: times to a hundredth, which is what a loop can tell.</summary>
public static class TeamEffortText
{
    /// <remarks>Whole hundredths: seconds as a fraction can end a tick short, and the text cuts the rest off.</remarks>
    public static string Time(EffectiveDisplaySettings display, double seconds) =>
        display.Duration(TimeSpan.FromMilliseconds((long)Math.Round(seconds * 100) * 10), 2);

    /// <summary>A lap or a gap in seconds: "16.02".</summary>
    public static string Lap(EffectiveDisplaySettings display, double seconds) =>
        seconds >= 60 ? Time(display, seconds) : seconds.ToString("0.00", display.NumberCulture);

    /// <summary>"+0.31", "−0.12" or "0.00".</summary>
    public static string Change(EffectiveDisplaySettings display, double seconds) =>
        seconds.ToString("+0.00;−0.00;0.00", display.NumberCulture);

    public static string Metres(EffectiveDisplaySettings display, double metres) => display.Distance(metres, "N0");
}
