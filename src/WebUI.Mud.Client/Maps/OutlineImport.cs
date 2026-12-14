using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace VeloTime.WebUI.Mud.Client.Maps;

/// <summary>
/// Reads a track for a layout outline from a GPX file (track or route points) or GeoJSON (a LineString or
/// MultiLineString geometry, Feature or FeatureCollection; the first line found wins), as <c>[longitude, latitude]</c>
/// pairs. See docs/track-map-plan.md "Editing on a map".
/// </summary>
public static class OutlineImport
{
    /// <summary>Largest import accepted, in bytes (a long GPS recording at one point a second fits easily).</summary>
    public const long MaximumBytes = 10 * 1024 * 1024;

    /// <summary>The track's points, or null with <paramref name="error"/> set to a resource key.</summary>
    public static IReadOnlyList<double[]>? Parse(string text, out string? error)
    {
        error = null;
        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        try
        {
            var points = trimmed.StartsWith('<') ? ParseGpx(trimmed) : ParseGeoJson(trimmed);
            if (points is null || points.Count < 2) { error = "OutlineImportNoTrack"; return null; }
            if (points.Any(point => !double.IsFinite(point[0]) || point[0] is < -180 or > 180
                || !double.IsFinite(point[1]) || point[1] is < -90 or > 90))
            { error = "OutlineImportBadCoordinates"; return null; }
            return points;
        }
        // Missing GeoJSON members (KeyNotFoundException) and short coordinate arrays (IndexOutOfRangeException) are unreadable too.
        catch (Exception exception) when (exception is XmlException or JsonException or FormatException or InvalidOperationException
            or KeyNotFoundException or IndexOutOfRangeException)
        {
            error = "OutlineImportUnreadable";
            return null;
        }
    }

    private static List<double[]>? ParseGpx(string text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(text), settings);
        var document = XDocument.Load(reader);
        var points = document.Descendants().Where(element => element.Name.LocalName == "trkpt").ToList();
        if (points.Count == 0) points = document.Descendants().Where(element => element.Name.LocalName == "rtept").ToList();
        return points.Select(point => new[]
        {
            double.Parse((string?)point.Attribute("lon") ?? throw new FormatException(), System.Globalization.CultureInfo.InvariantCulture),
            double.Parse((string?)point.Attribute("lat") ?? throw new FormatException(), System.Globalization.CultureInfo.InvariantCulture)
        }).ToList();
    }

    private static List<double[]>? ParseGeoJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        return FindLine(document.RootElement);
    }

    private static List<double[]>? FindLine(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("type", out var type)) return null;
        switch (type.GetString())
        {
            case "LineString":
                return Positions(element.GetProperty("coordinates"));
            case "MultiLineString":
                return element.GetProperty("coordinates").EnumerateArray().Select(Positions).FirstOrDefault(line => line.Count >= 2);
            case "Feature":
                return element.TryGetProperty("geometry", out var geometry) ? FindLine(geometry) : null;
            case "FeatureCollection":
                return element.GetProperty("features").EnumerateArray().Select(FindLine).FirstOrDefault(line => line is { Count: >= 2 });
            case "GeometryCollection":
                return element.GetProperty("geometries").EnumerateArray().Select(FindLine).FirstOrDefault(line => line is { Count: >= 2 });
            default:
                return null;
        }
    }

    private static List<double[]> Positions(JsonElement coordinates) =>
        coordinates.EnumerateArray().Select(position =>
        {
            var values = position.EnumerateArray().Take(2).Select(value => value.GetDouble()).ToArray();
            return values.Length == 2 ? values : throw new FormatException();
        }).ToList();
}
