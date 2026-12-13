namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The facility a page is about, read from its URL so it is known during prerender (issue #213): the
/// <c>facilityId</c> query of Today and Hall of Fame, or the first segment after <c>/results/</c>. Null on pages
/// about no single facility, such as Today with all facilities.
/// </summary>
public static class NotificationPageFacility
{
    public static Guid? From(string? uri)
    {
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return null;
        foreach (var pair in parsed.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && string.Equals(Uri.UnescapeDataString(parts[0]), "facilityId", StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(Uri.UnescapeDataString(parts[1]), out var id) && id != Guid.Empty)
                return id;
        }
        var segments = parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 && string.Equals(segments[0], "results", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(segments[1], out var facility) && facility != Guid.Empty ? facility : null;
    }
}
