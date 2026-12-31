using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.Beta;

/// <summary>A feature that is live but still being tested. The beta banner tells users so and links to a bug report.</summary>
/// <param name="Name">English name, used in the bug report whatever language the reporter reads VeloTime in.</param>
/// <param name="NameKey">Resource key of the name shown on the banner.</param>
/// <param name="Paths">
/// Base-relative paths whose pages, and every page below them, show the banner. Empty for a feature that is only part
/// of a page: put <c>&lt;BetaBanner Feature="..." /&gt;</c> in that part instead.
/// </param>
public sealed record BetaFeature(string Name, string NameKey, params IReadOnlyList<string> Paths);

/// <summary>
/// The features in testing (docs/guides/webui.md "Features in testing"). Add a feature here to mark it, and remove it
/// when it is finished.
/// </summary>
public static class BetaFeatures
{
    public static readonly BetaFeature DragArea = new("CdA analysis", "BetaDragArea");
    public static readonly BetaFeature TeamPursuit = new("Team pursuit", "BetaTeamPursuit", RiderRoutes.Teams);
    public static readonly BetaFeature Coaching = new("Coaching views", "BetaCoaching", RiderRoutes.Coaching);

    public static readonly IReadOnlyList<BetaFeature> All = [DragArea, TeamPursuit, Coaching];

    /// <summary>The feature a base-relative address belongs to, or null.</summary>
    public static BetaFeature? ForPath(string relativePath)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/');
        return All.FirstOrDefault(feature => feature.Paths.Any(start =>
            path.Equals(start, StringComparison.OrdinalIgnoreCase) || path.StartsWith(start + "/", StringComparison.OrdinalIgnoreCase)));
    }
}
