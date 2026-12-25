using System.Net.Http.Json;
using System.Text.Json.Serialization;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;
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
    /// <summary>
    /// The layouts the facility runs now (several can run at once); between runs, the one it ran last; before any, the
    /// next one. Empty when no layout is assigned.
    /// </summary>
    public IReadOnlyList<FacilityMapTrack> Tracks { get; init; } = [];

    /// <summary>Where the facility sits: the pin, else the start of its first outline.</summary>
    [JsonIgnore]
    public double[]? Position =>
        Latitude is { } latitude && Longitude is { } longitude ? [longitude, latitude]
            : Tracks.Select(track => track.Outline?.FirstOrDefault()).FirstOrDefault(point => point is not null);

    /// <summary>Every outline point, for zooming to the facility.</summary>
    [JsonIgnore]
    public IReadOnlyList<double[]> OutlinePoints => Tracks.SelectMany(track => track.Outline ?? []).ToList();

    /// <summary>The distinct lap lengths of the closed layouts, in metres.</summary>
    [JsonIgnore]
    public IReadOnlyList<double> LapLengths => Tracks
        .Where(track => track.Closed && track.Segments.Count > 0)
        .Select(track => Math.Round(track.Segments.Sum(segment => segment.Length), 1))
        .Distinct().ToList();

    /// <summary>What the map needs to show who rides here now; null without an outline or while Website is off (no live times then).</summary>
    public TrackMapLive? Live() =>
        !WebsiteOff && Tracks.Select(track => track.Live()).OfType<TrackMapLiveTrack>().ToList() is { Count: > 0 } tracks ? new(Id, tracks) : null;

    /// <summary>Each outline coloured by segment, with course points and direction arrows; the first one's lap line.</summary>
    public TrackMapOverlay OutlineOverlay()
    {
        var overlays = Tracks.Select(track => track.Overlay()).Where(overlay => overlay.Lines.Count > 0).ToList();
        if (overlays.Count == 0) return TrackMapOverlay.Empty;
        return overlays[0] with
        {
            Lines = overlays.SelectMany(overlay => overlay.Lines).ToList(),
            Points = overlays.SelectMany(overlay => overlay.Points).ToList(),
            Arrows = overlays.SelectMany(overlay => overlay.Arrows).ToList(),
        };
    }
}

/// <summary>A layout on the facility map.</summary>
public sealed class FacilityMapTrack
{
    public Guid Id { get; init; }
    /// <summary>The outline as <c>[longitude, latitude]</c> pairs; null when the layout has none.</summary>
    public double[][]? Outline { get; init; }
    /// <summary>The layout is a loop (its last segment ends at the lap line).</summary>
    public bool Closed { get; init; }
    /// <summary>The segments in riding order.</summary>
    public IReadOnlyList<FacilityMapSegment> Segments { get; init; } = [];

    public TrackMapOverlay Overlay() =>
        Outline is { Length: >= 2 } outline
            ? TrackMapOverlays.ForLayout(outline, Segments.Select(segment => new TrackMapSegment(segment.StartName, segment.EndName,
                segment.Length, segment.StartTimed, segment.EndTimed, segment.StartId, segment.EndId)).ToList(), Closed)
            : TrackMapOverlay.Empty;

    public TrackMapLiveTrack? Live()
    {
        var course = Segments.Select((segment, order) => new CourseSegmentHistoryDTO
        {
            Order = order, StartPointId = segment.StartId, EndPointId = segment.EndId, Length = segment.Length
        }).ToList();
        var lap = LayoutGeometry.LapLength(course);
        if (Outline is not { Length: >= 2 } outline || lap <= 0) return null;
        var timed = Segments.Where(segment => segment.StartTimed).Select(segment => segment.StartId)
            .Concat(Segments.Where(segment => segment.EndTimed).Select(segment => segment.EndId)).ToHashSet();
        return new(Id, Closed, lap, outline, LayoutGeometry.PointOffsets(course)
            .Select(point => new TrackMapLivePoint(point.Key, point.Value, timed.Contains(point.Key))).ToList());
    }
}

/// <summary>A segment; the timed flags say whether its points have a timing loop now.</summary>
public sealed record FacilityMapSegment(Guid StartId, string StartName, Guid EndId, string EndName, double Length,
    bool StartTimed = false, bool EndTimed = false);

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
