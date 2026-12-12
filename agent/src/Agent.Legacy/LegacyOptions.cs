using System.ComponentModel.DataAnnotations;
using VeloTime.Agent.Configuration;

namespace VeloTime.Agent.Legacy;

/// <summary>Settings for the legacy (VeloTimer v1) source, bound from the <c>Legacy</c> configuration section.</summary>
internal sealed class LegacyOptions
{
    public const string Section = "Legacy";

    /// <summary>The connection string name of the v1 database; the same one <c>Users.Migration</c> uses.</summary>
    public const string ConnectionName = "velotimerdb";

    /// <summary>
    /// The v1 database. Set in Admin as a secret; when empty, <c>ConnectionStrings:velotimerdb</c> from the local
    /// configuration is used (development, and agents not yet moved to remote settings).
    /// </summary>
    [Display(Name = "v1 database", Description = "Connection string of the VeloTimer v1 database (read-only access is enough).")]
    [AgentSecret, RestartRequired]
    public string? ConnectionString { get; set; }

    /// <summary>The v1 <c>track.slug</c> whose passings are replayed. v1 has one track.</summary>
    [Display(Name = "Track", Description = "v1 track slug whose passings are replayed.")]
    [Required, RegularExpression("^[a-z0-9-]+$"), RestartRequired]
    public string TrackSlug { get; set; } = "sola-arena";

    /// <summary>
    /// The moment the live X2 agent took over in v2. Nothing at or after it is ever read, whatever range a replay
    /// asks for, so legacy and live passings never overlap. Unset means no limit (v1 is still the source of truth).
    /// </summary>
    [Display(Name = "Cut-over (UTC)", Description = "When the live agent took over. Nothing at or after it is read.")]
    [RestartRequired]
    public DateTime? CutoverUtc { get; set; }

    /// <summary>Rows read from v1 per query.</summary>
    [Display(Name = "Page size", Description = "Rows read from v1 per query.")]
    [Range(100, 10_000), RestartRequired]
    public int PageSize { get; set; } = 1000;

    /// <summary>Time between attempts to read the v1 layout while the database cannot be reached.</summary>
    [Display(Name = "Start-up retry", Description = "Wait between attempts to read the v1 layout while the database cannot be reached.")]
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00"), RestartRequired]
    public TimeSpan StartupRetry { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Configuration defaults the legacy agent starts from; any configuration source overrides them.</summary>
internal static class LegacyDefaults
{
    public static readonly IReadOnlyDictionary<string, string?> Settings = new Dictionary<string, string?>
    {
        // Passings are read from v1, never sent live, so the agent store has nothing to replay on its own.
        ["Agent:Replay:AgentStoreEnabled"] = "false",
        ["Agent:Replay:ChunkSize"] = "500",
        ["Agent:Replay:ChunkPause"] = "00:00:00.100",
        // One request may cover years of history.
        ["Agent:Replay:SourceMaxDuration"] = "1.00:00:00",
        ["Legacy:TrackSlug"] = "sola-arena",
        ["Legacy:PageSize"] = "1000"
    };
}
