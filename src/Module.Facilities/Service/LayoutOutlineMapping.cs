using NetTopologySuite;
using NetTopologySuite.Geometries;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Model;

namespace VeloTime.Module.Facilities.Service;

/// <summary>
/// Converts map outlines and pins between the stored NetTopologySuite geometries (SRID 4326, X = longitude) and the
/// <c>[longitude, latitude]</c> pairs the API exchanges (docs/track-map-plan.md).
/// </summary>
public static class LayoutOutlineMapping
{
    private static readonly GeometryFactory Factory =
        NtsGeometryServices.Instance.CreateGeometryFactory(new PrecisionModel(PrecisionModel.Floating.Value), 4326);

    public static IReadOnlyList<double[]>? ToPairs(LineString? outline) =>
        outline?.Coordinates.Select(coordinate => new[] { coordinate.X, coordinate.Y }).ToList();

    public static LineString ToLineString(IReadOnlyList<double[]> pairs) =>
        Factory.CreateLineString(pairs.Select(pair => new Coordinate(pair[0], pair[1])).ToArray());

    public static Point ToPoint(double longitude, double latitude) => Factory.CreatePoint(new Coordinate(longitude, latitude));

    public static CourseLayoutOutlineSourceDTO? ToDto(CourseLayoutOutlineSource? source) => source is null ? null
        : new CourseLayoutOutlineSourceDTO(source.Kind,
            source is { CentreLongitude: { } longitude, CentreLatitude: { } latitude, HeadingDegrees: { } heading,
                BendRadiusMetres: { } radius }
                ? new CourseLayoutOvalDTO(longitude, latitude, heading, radius, source.LapLineOffsetMetres ?? 0)
                : null);

    public static CourseLayoutOutlineSource? FromDto(CourseLayoutOutlineSourceDTO? source) => source is null ? null
        : new CourseLayoutOutlineSource
        {
            Kind = source.Kind,
            CentreLongitude = source.Oval?.CentreLongitude,
            CentreLatitude = source.Oval?.CentreLatitude,
            HeadingDegrees = source.Oval?.HeadingDegrees,
            BendRadiusMetres = source.Oval?.BendRadiusMetres,
            LapLineOffsetMetres = source.Oval?.LapLineOffsetMetres
        };
}
