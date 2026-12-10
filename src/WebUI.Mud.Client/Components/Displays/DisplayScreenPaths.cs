namespace VeloTime.WebUI.Mud.Client.Components.Displays;

/// <summary>
/// Info screen addresses, kept short for TV on-screen keyboards: <c>/d/{slug}</c> for the screen and <c>/d/{slug}/b</c>
/// (then <c>/d/{slug}/b/{page}</c>) for the no-JavaScript basic screen. The older <c>/display/{slug}</c> and
/// <c>/display/{slug}/basic</c> addresses redirect here.
/// </summary>
public static class DisplayScreenPaths
{
    /// <summary>The path prefix of every info screen.</summary>
    public const string Prefix = "/d/";

    /// <summary>The screen path, the slug percent-encoded.</summary>
    public static string Screen(string slug) => Prefix + Uri.EscapeDataString(slug);

    /// <summary>The basic screen path: <c>/d/{slug}/b</c> for page 0, else <c>/d/{slug}/b/{page}</c>.</summary>
    public static string Basic(string slug, int page = 0) =>
        Screen(slug) + "/b" + (page > 0 ? "/" + page.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
}
