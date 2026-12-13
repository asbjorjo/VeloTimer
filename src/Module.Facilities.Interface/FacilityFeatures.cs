namespace VeloTime.Module.Facilities.Interface;

/// <summary>
/// The paid features a facility can have switched on (docs/facility-subscription-plan.md). Website makes the
/// facility's timing data visible; Info screens is an add-on that is only in effect while Website is.
/// </summary>
public static class FacilityFeatures
{
    public const string Website = "website";
    public const string Displays = "displays";

    public static readonly IReadOnlyList<string> All = [Website, Displays];

    public static bool IsKnown(string? feature) => feature is Website or Displays;
}

/// <summary>Shared cache keys for the facility visibility snapshot. Facilities removes the key after every change.</summary>
public static class FacilitySubscriptionCacheKeys
{
    public const string Visibility = "velotime:facilities:subscriptions:v1";

    /// <summary>Readers keep the snapshot at most this long, so a missed eviction or a passed end date heals by itself.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
}
