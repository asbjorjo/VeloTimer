using Microsoft.Extensions.Configuration;

namespace VeloTime.WebUI.Mud.Client.Maps;

/// <summary>
/// A background map for <see cref="TrackMap"/>. <see cref="Kind"/> <c>raster</c> takes an XYZ tile URL template
/// (<c>{z}</c>, <c>{x}</c>, <c>{y}</c>); <c>style</c> takes a MapLibre style URL. <see cref="Bounds"/>
/// (<c>[west, south, east, north]</c>) limits where a basemap is picked by default; one without bounds covers the world.
/// </summary>
public sealed record MapBasemap
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = RasterKind;
    public string Url { get; init; } = "";
    /// <summary>The URL used in dark mode; the light one when empty.</summary>
    public string? DarkUrl { get; init; }
    public string? Attribution { get; init; }
    public double[]? Bounds { get; init; }
    public int MaxZoom { get; init; } = 19;

    public const string RasterKind = "raster";
    public const string StyleKind = "style";

    public bool Covers(double longitude, double latitude) => Bounds is not { Length: 4 } box
        || longitude >= box[0] && latitude >= box[1] && longitude <= box[2] && latitude <= box[3];
}

/// <summary>
/// Basemaps from <c>Maps:Basemaps</c> in configuration, or the defaults: Kartverket's topographic map in Norway and
/// OpenFreeMap everywhere (docs/track-map-plan.md "Map services and library"). Both are free and keyless.
/// </summary>
public static class MapBasemaps
{
    public const string Section = "Maps:Basemaps";

    public static IReadOnlyList<MapBasemap> Defaults { get; } =
    [
        new()
        {
            Id = "kartverket",
            Name = "Kartverket",
            Kind = MapBasemap.RasterKind,
            Url = "https://cache.kartverket.no/v1/wmts/1.0.0/topo/default/webmercator/{z}/{y}/{x}.png",
            DarkUrl = "https://cache.kartverket.no/v1/wmts/1.0.0/topograatone/default/webmercator/{z}/{y}/{x}.png",
            Attribution = "© <a href=\"https://www.kartverket.no/\" target=\"_blank\" rel=\"noopener\">Kartverket</a>",
            // Mainland Norway; Svalbard is left to OpenFreeMap.
            Bounds = [4.0, 57.8, 31.3, 71.3],
            MaxZoom = 18
        },
        new()
        {
            Id = "openfreemap",
            Name = "OpenFreeMap",
            Kind = MapBasemap.StyleKind,
            Url = "https://tiles.openfreemap.org/styles/liberty",
            DarkUrl = "https://tiles.openfreemap.org/styles/dark",
            MaxZoom = 20
        }
    ];

    public static IReadOnlyList<MapBasemap> Load(IConfiguration? configuration)
    {
        var configured = configuration?.GetSection(Section).Get<List<MapBasemap>>();
        return configured is { Count: > 0 } list && list.All(basemap => !string.IsNullOrWhiteSpace(basemap.Id) && !string.IsNullOrWhiteSpace(basemap.Url))
            ? list
            : Defaults;
    }

    /// <summary>The first basemap whose bounds hold the point, else the first without bounds, else the first.</summary>
    /// <summary>The first regional basemap covering every point, else a worldwide one (an overview across regions).</summary>
    public static MapBasemap PickFor(IReadOnlyList<MapBasemap> basemaps, IReadOnlyCollection<double[]> points) =>
        points.Count == 0 ? basemaps[0]
        : basemaps.FirstOrDefault(basemap => basemap.Bounds is not null && points.All(point => basemap.Covers(point[0], point[1])))
          ?? basemaps.FirstOrDefault(basemap => basemap.Bounds is null)
          ?? basemaps[0];

    public static MapBasemap PickFor(IReadOnlyList<MapBasemap> basemaps, double longitude, double latitude) =>
        basemaps.FirstOrDefault(basemap => basemap.Bounds is not null && basemap.Covers(longitude, latitude))
        ?? basemaps.FirstOrDefault(basemap => basemap.Bounds is null)
        ?? basemaps[0];
}
