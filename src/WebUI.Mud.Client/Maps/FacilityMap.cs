using System.Net.Http.Json;
using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.WebUI.Mud.Client.Maps;

/// <summary>
/// A facility as the public map shows it (docs/track-map-plan.md, phase 3): its pin and the outline of the layout it runs
/// now. Only facilities riders may see are listed (Website in effect; platform admins get every facility, marked).
/// </summary>
public sealed class FacilityMapView
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public SportType Sport { get; init; } = SportProfiles.DefaultSport;
    /// <summary>Website is not in effect (only platform admins get such facilities).</summary>
    public bool WebsiteOff { get; init; }
    /// <summary>The map pin (WGS84 degrees); null when the facility has none.</summary>
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    /// <summary>The active layout's outline as <c>[longitude, latitude]</c> pairs; null when it has none.</summary>
    public double[][]? Outline { get; init; }
    /// <summary>The active layout is a loop (its last segment ends at the lap line).</summary>
    public bool Closed { get; init; }
    /// <summary>The active layout's segments in riding order, for colouring the outline.</summary>
    public IReadOnlyList<FacilityMapSegment> Segments { get; init; } = [];

    /// <summary>Where the facility sits: the pin, else the start of its outline.</summary>
    public double[]? Position =>
        Latitude is { } latitude && Longitude is { } longitude ? [longitude, latitude] : Outline?.FirstOrDefault();

    /// <summary>The outline coloured by segment, with course points, lap line and direction arrows.</summary>
    public TrackMapOverlay OutlineOverlay() =>
        Outline is { Length: >= 2 } outline
            ? TrackMapOverlays.ForLayout(outline, Segments.Select(segment => new TrackMapSegment(segment.StartName, segment.EndName,
                segment.Length, true, true, segment.StartId, segment.EndId)).ToList(), Closed)
            : TrackMapOverlay.Empty;
}

public sealed record FacilityMapSegment(Guid StartId, string StartName, Guid EndId, string EndName, double Length);

public interface IFacilityMapService
{
    Task<IReadOnlyList<FacilityMapView>> GetFacilityMapAsync(CancellationToken cancellationToken = default);
}

/// <summary>The facility map from the WebUI host (<c>GET api/facilities/map</c>).</summary>
public sealed class FacilityMapHttpService(HttpClient httpClient) : IFacilityMapService
{
    public async Task<IReadOnlyList<FacilityMapView>> GetFacilityMapAsync(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<FacilityMapView>>("api/facilities/map", cancellationToken) ?? [];
}
