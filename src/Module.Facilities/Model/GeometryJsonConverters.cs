using System.Text.Json;
using System.Text.Json.Serialization;
using NetTopologySuite.Geometries;

namespace VeloTime.Module.Facilities.Model;

/// <summary>
/// Writes a <see cref="Point"/> as <c>[longitude, latitude]</c> (SRID 4326), so entities that hold one survive the
/// System.Text.Json distributed cache serializer, which cannot serialize NetTopologySuite geometries.
/// </summary>
public sealed class PointJsonConverter : JsonConverter<Point>
{
    public override Point? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        var pair = JsonSerializer.Deserialize<double[]>(ref reader, options)
            ?? throw new JsonException("A point must be a [longitude, latitude] array.");
        return pair.Length == 2
            ? new Point(pair[0], pair[1]) { SRID = 4326 }
            : throw new JsonException("A point must be a [longitude, latitude] array.");
    }

    public override void Write(Utf8JsonWriter writer, Point value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteEndArray();
    }
}

/// <summary>Writes a <see cref="LineString"/> as an array of <c>[longitude, latitude]</c> pairs (SRID 4326).</summary>
public sealed class LineStringJsonConverter : JsonConverter<LineString>
{
    public override LineString? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        var pairs = JsonSerializer.Deserialize<double[][]>(ref reader, options)
            ?? throw new JsonException("A line must be an array of [longitude, latitude] pairs.");
        if (pairs.Any(pair => pair.Length != 2)) throw new JsonException("A line must be an array of [longitude, latitude] pairs.");
        return new LineString(pairs.Select(pair => new Coordinate(pair[0], pair[1])).ToArray()) { SRID = 4326 };
    }

    public override void Write(Utf8JsonWriter writer, LineString value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var coordinate in value.Coordinates)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(coordinate.X);
            writer.WriteNumberValue(coordinate.Y);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    }
}
