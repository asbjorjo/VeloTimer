using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Facilities.Client;

namespace VeloTime.Module.Conditions.Service;

/// <summary>
/// The facility settings conditions need, read from Facilities. A flat class with settable properties so the module
/// cache serializer can round-trip it.
/// </summary>
public sealed class ConditionsFacility
{
    public Guid Id { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? Elevation { get; set; }
    public ConditionsEnvironment Environment { get; set; }
    /// <summary>Inverted so a missing value reads as on.</summary>
    public bool ConditionsOff { get; set; }
    public double? IndoorTemperature { get; set; }
    public double? IndoorRelativeHumidity { get; set; }
    /// <summary>The facility's IANA time zone, for day buckets.</summary>
    public string TimeZone { get; set; } = "UTC";

    public bool HasLocation => Latitude is not null && Longitude is not null;
}

public sealed class ConditionsFacilityList
{
    public List<ConditionsFacility> Facilities { get; set; } = [];
}

/// <summary>Reads every facility's settings from Facilities, cached for a minute across replicas.</summary>
public sealed class ConditionsFacilities(IFacilitiesClient facilities, HybridCache cache)
{
    private const string Key = "conditions:facilities";
    /// <summary>How stale a replica's facility settings can be.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);
    private static readonly HybridCacheEntryOptions Options = new()
    {
        Expiration = CacheFor,
        LocalCacheExpiration = CacheFor,
    };

    public async Task<IReadOnlyList<ConditionsFacility>> GetAsync(CancellationToken cancellationToken) =>
        (await cache.GetOrCreateAsync(Key, facilities, static async (client, token) => new ConditionsFacilityList
        {
            Facilities = (await client.ListFacilitiesAsync(cancellationToken: token)).Where(facility => facility is not null)
                .Select(facility => new ConditionsFacility
                {
                    Id = facility.Id,
                    Latitude = facility.Latitude,
                    Longitude = facility.Longitude,
                    Elevation = facility.Elevation,
                    Environment = facility.Environment == FacilityEnvironment.Outdoor ? ConditionsEnvironment.Outdoor : ConditionsEnvironment.Indoor,
                    ConditionsOff = !facility.AtmosphericConditions,
                    IndoorTemperature = facility.IndoorTemperature,
                    IndoorRelativeHumidity = facility.IndoorRelativeHumidity,
                    TimeZone = string.IsNullOrWhiteSpace(facility.TimeZone) ? "UTC" : facility.TimeZone,
                }).ToList(),
        }, Options, cancellationToken: cancellationToken)).Facilities;
}
