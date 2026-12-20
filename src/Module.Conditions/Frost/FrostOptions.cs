namespace VeloTime.Module.Conditions.Frost;

/// <summary>Configuration section <c>Conditions:Frost</c>.</summary>
public sealed class FrostOptions
{
    public const string Section = "Conditions:Frost";

    /// <summary>Fetch observations at all. Tests and local runs without network turn it off.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// The Frost client id (https://frost.met.no/auth/requestCredentials.html), sent as the basic-auth user name. Without
    /// one, observations are not offered. Set in deployment configuration, never in the repository.
    /// </summary>
    public string? ClientId { get; set; }
    /// <summary>How often the worker looks for due sources.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);
    /// <summary>The farthest a station may be from the facility's pin.</summary>
    public double MaximumStationDistance { get; set; } = 50_000;
    /// <summary>The time span one observations request covers.</summary>
    public TimeSpan Chunk { get; set; } = TimeSpan.FromDays(31);
    /// <summary>Requests one source makes in a round before giving the next source its turn.</summary>
    public int ChunksPerRound { get; set; } = 10;
    /// <summary>
    /// The pause between two requests. Frost's terms ask users above one request a second on average to get in touch,
    /// so the default stays under that.
    /// </summary>
    public TimeSpan RequestSpacing { get; set; } = TimeSpan.FromSeconds(1.5);
    /// <summary>Once caught up, how long until the latest hours are fetched again.</summary>
    public TimeSpan FollowInterval { get; set; } = TimeSpan.FromHours(6);
    /// <summary>
    /// Hours fetched again on each follow-up: stations report late and MET's quality control corrects values afterwards.
    /// </summary>
    public TimeSpan Overlap { get; set; } = TimeSpan.FromHours(24);
    /// <summary>The wait after a failed fetch.</summary>
    public TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromMinutes(30);
}
