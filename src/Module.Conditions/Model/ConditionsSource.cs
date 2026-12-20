using VeloTime.Module.Conditions.Interface;

namespace VeloTime.Module.Conditions.Model;

/// <summary>
/// Where readings for a facility come from (docs/atmospheric-conditions-plan.md, "Data model"). The MET Norway forecast
/// is fetched hourly; MET observations (Frost) are backfilled from a date and then followed. The fetch bookkeeping lives
/// here so any replica can claim a due fetch. Facility sensors (phase 4) push readings through an agent; each sensor is
/// its own source, keyed by <see cref="SensorKey"/>.
/// </summary>
public class ConditionsSource
{
    public Guid Id { get; init; }
    public Guid FacilityId { get; init; }
    public ConditionsSourceKind Kind { get; init; }
    /// <summary>
    /// Tells sources of one kind apart at a facility: <c>{installation id}/{sensor id}</c> for facility sensors, empty
    /// for MET.
    /// </summary>
    public string SensorKey { get; init; } = "";
    /// <summary>Where a sensor measures; null for MET (always outside).</summary>
    public ConditionsEnvironment? Placement { get; set; }
    /// <summary>Not before this time may the source be fetched again (MET's <c>Expires</c>, at least 55 minutes on).</summary>
    public DateTimeOffset NextFetchAt { get; set; }
    /// <summary>A replica fetching this source holds it until then; null when nobody does.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }
    /// <summary>The last fetch (MET) or the last reading received (sensors).</summary>
    public DateTimeOffset? LastFetchedAt { get; set; }
    /// <summary>The <c>Last-Modified</c> header of the last response, sent back as <c>If-Modified-Since</c>.</summary>
    public string? LastModified { get; set; }
    /// <summary>The request path of the last success; <see cref="LastModified"/> only applies to the same request.</summary>
    public string? LastQuery { get; set; }
    /// <summary>The last failure, cleared by the next success.</summary>
    public string? LastError { get; set; }

    // Observations (MetObservation) only.
    /// <summary>The Frost station id the observations come from, chosen as the nearest with air pressure.</summary>
    public string? Station { get; set; }
    public string? StationName { get; set; }
    /// <summary>Metres from the facility's pin.</summary>
    public double? StationDistance { get; set; }
    /// <summary>Metres above sea level.</summary>
    public double? StationElevation { get; set; }
    /// <summary>Observations are stored up to here; the next fetch starts at this hour.</summary>
    public DateTimeOffset? Cursor { get; set; }
}
