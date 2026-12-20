using FacilitiesContract = VeloTime.Module.Facilities.Interface.Data;
using FacilitiesClient = VeloTime.Module.Facilities.Client;

namespace VeloTime.WebUI.Mud.Services;

// Private cache payloads only: generated client DTOs and returned contract DTOs
// contain mutable collection properties and must never be shared with callers.
// Preserve reference metadata requires objects to exist before their nested
// properties are read; do not bind these payloads through positional constructors.
internal sealed record FacilityLookupSnapshot
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string TimeZone { get; init; } = "";
    public Guid[] LayoutIds { get; init; } = [];
    /// <summary>Inverted so snapshots cached before the switch existed read as live timing on.</summary>
    public bool LiveTimingOff { get; init; }
    /// <summary>The facility's official opening as a local date; null when it has none.</summary>
    public DateOnly? OpeningDate { get; init; }
    /// <summary>The facility's current sport (a Facilities <c>SportType</c> name); older snapshots read as track cycling.</summary>
    public string Sport { get; init; } = nameof(VeloTime.Module.Facilities.Interface.Sports.SportType.TrackCycling);
    /// <summary>The facility's map pin (WGS84 degrees); null when not set.</summary>
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    /// <summary>Metres above sea level; null when not set.</summary>
    public double? Elevation { get; init; }
    /// <summary>A Facilities <c>FacilityEnvironment</c> name; older snapshots read as indoor.</summary>
    public string Environment { get; init; } = nameof(VeloTime.Module.Facilities.Interface.FacilityEnvironment.Indoor);
    /// <summary>Inverted so snapshots cached before the switch existed read as conditions on.</summary>
    public bool AtmosphericConditionsOff { get; init; }
    /// <summary>The hall's typical temperature in kelvin; null when unknown.</summary>
    public double? IndoorTemperature { get; init; }
    /// <summary>The hall's typical relative humidity, 0 to 1; null when unknown.</summary>
    public double? IndoorRelativeHumidity { get; init; }
    public FacilityLookupSnapshot() { }
    public FacilityLookupSnapshot(Guid id, string name, string timeZone, Guid[] layoutIds, bool liveTimingOff = false) =>
        (Id, Name, TimeZone, LayoutIds, LiveTimingOff) = (id, name, timeZone, layoutIds, liveTimingOff);
}

internal sealed record CoursePointLookupSnapshot
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public Guid? TimingPointId { get; init; }
    public CoursePointLookupSnapshot() { }
    public CoursePointLookupSnapshot(Guid id, string name, Guid? timingPointId) =>
        (Id, Name, TimingPointId) = (id, name, timingPointId);
}

internal sealed record SegmentLookupSnapshot
{
    public Guid Id { get; init; }
    public int Order { get; init; }
    public double Length { get; init; }
    public CoursePointLookupSnapshot Start { get; init; } = new();
    public CoursePointLookupSnapshot End { get; init; } = new();
    public SegmentLookupSnapshot() { }
    public SegmentLookupSnapshot(Guid id, int order, double length,
        CoursePointLookupSnapshot start, CoursePointLookupSnapshot end) =>
        (Id, Order, Length, Start, End) = (id, order, length, start, end);
}

internal sealed record LayoutLookupSnapshot
{
    public Guid Id { get; init; }
    public Guid FacilityId { get; init; }
    public SegmentLookupSnapshot[] Segments { get; init; } = [];
    /// <summary>The map outline as <c>[longitude, latitude]</c> pairs; null when not drawn.</summary>
    public double[][]? Outline { get; init; }
    /// <summary>How the outline was made (flattened: positional records cannot nest in cache payloads).</summary>
    public string? OutlineKind { get; init; }
    /// <summary>Oval parameters: centre longitude, centre latitude, heading, bend radius, lap line offset.</summary>
    public double[]? OutlineOval { get; init; }
    public LayoutLookupSnapshot() { }
    public LayoutLookupSnapshot(Guid id, Guid facilityId, SegmentLookupSnapshot[] segments) =>
        (Id, FacilityId, Segments) = (id, facilityId, segments);
}

/// <summary>One period in which the facility runs a layout, or a course point has a timing loop; null bounds are open.</summary>
internal sealed record EffectiveIdSnapshot
{
    public Guid Id { get; init; }
    public DateTimeOffset? ValidFromUtc { get; init; }
    public DateTimeOffset? ValidToUtc { get; init; }

    public bool Covers(DateTimeOffset at) => (ValidFromUtc is null || ValidFromUtc <= at) && (ValidToUtc is null || at < ValidToUtc);
}

/// <summary>From a facility's course history, what the public map needs: when each layout runs and which points are timed.</summary>
internal sealed record FacilityCourseMapSnapshot
{
    public EffectiveIdSnapshot[] Layouts { get; init; } = [];
    public EffectiveIdSnapshot[] TimedPoints { get; init; } = [];
}

internal static class FacilityLookupSnapshots
{
    public static FacilityCourseMapSnapshot CourseMap(FacilitiesClient.FacilityCourseHistoryDTO? history, Guid facilityId)
    {
        if (history is null || history.FacilityId != facilityId || history.Layouts is null)
            throw new InvalidDataException("The facility course history is invalid.");
        return new()
        {
            Layouts = history.Layouts
                .Where(layout => layout is not null && layout.LayoutId != Guid.Empty)
                .SelectMany(layout => (layout.Assignments ?? []).Select(interval => new EffectiveIdSnapshot
                {
                    Id = layout.LayoutId, ValidFromUtc = interval.ValidFromUtc, ValidToUtc = interval.ValidToUtc
                }))
                .ToArray(),
            TimedPoints = (history.Associations ?? [])
                .Where(association => association is not null && association.CoursePointId != Guid.Empty)
                .Select(association => new EffectiveIdSnapshot
                {
                    Id = association.CoursePointId, ValidFromUtc = association.ValidFromUtc, ValidToUtc = association.ValidToUtc
                })
                .ToArray(),
        };
    }

    /// <summary>
    /// The layouts the facility runs at <paramref name="now"/> (several may run at once); between runs, the one it ran
    /// last; before any, the first one it will run. Empty when no layout is assigned.
    /// </summary>
    public static IReadOnlyList<Guid> ActiveLayouts(IReadOnlyList<EffectiveIdSnapshot> assignments, DateTimeOffset now)
    {
        var current = assignments.Where(a => a.Covers(now)).Select(a => a.Id).Distinct().ToList();
        if (current.Count > 0) return current;
        if (assignments.Where(a => a.ValidToUtc is { } end && end <= now).MaxBy(a => a.ValidToUtc) is { } last) return [last.Id];
        return assignments.Where(a => a.ValidFromUtc is { } start && start > now).MinBy(a => a.ValidFromUtc) is { } next ? [next.Id] : [];
    }

    public static FacilityLookupSnapshot[] Facilities(IEnumerable<FacilitiesClient.FacilityDTO>? response) =>
        (response ?? throw new InvalidDataException("The facility list is missing.")).Select(From).ToArray();

    public static LayoutLookupSnapshot[] Layouts(IEnumerable<FacilitiesClient.CourseLayoutDTO>? response, Guid facilityId) =>
        (response ?? throw new InvalidDataException("The course-layout list is missing."))
            .Select(layout => From(layout, null, facilityId)).ToArray();

    // The public layout list displays geometry only. Never retain time-sensitive association
    // IDs in its cache payload or reuse it as a current mapping projection.
    public static LayoutLookupSnapshot[] GeometryLayouts(IEnumerable<FacilitiesClient.CourseLayoutDTO>? response, Guid facilityId) =>
        Layouts(response, facilityId).Select(layout => layout with
        {
            Segments = layout.Segments.Select(segment => segment with
            {
                Start = segment.Start with { TimingPointId = null },
                End = segment.End with { TimingPointId = null }
            }).ToArray()
        }).ToArray();

    public static FacilityLookupSnapshot From(FacilitiesClient.FacilityDTO facility)
    {
        if (facility is null || facility.Id == Guid.Empty || string.IsNullOrWhiteSpace(facility.Name) ||
            !VeloTime.Module.Facilities.Interface.FacilityTimeZone.IsValid(facility.TimeZone) ||
            facility.Layouts is null || facility.Layouts.Any(id => id == Guid.Empty))
            throw new InvalidDataException("The facility response is invalid.");
        if (facility.Latitude.HasValue != facility.Longitude.HasValue)
            throw new InvalidDataException("The facility location is incomplete.");
        return new(facility.Id, facility.Name, facility.TimeZone, facility.Layouts.ToArray(), !facility.LiveTiming)
        {
            Sport = facility.CurrentSport.ToString(),
            Latitude = facility.Latitude,
            Longitude = facility.Longitude,
            OpeningDate = facility.OpeningDate is { } opening ? DateOnly.FromDateTime(opening.Date) : null,
            Elevation = facility.Elevation,
            Environment = facility.Environment.ToString(),
            AtmosphericConditionsOff = !facility.AtmosphericConditions,
            IndoorTemperature = facility.IndoorTemperature,
            IndoorRelativeHumidity = facility.IndoorRelativeHumidity
        };
    }

    public static LayoutLookupSnapshot From(FacilitiesClient.CourseLayoutDTO layout) => From(layout, null, null);

    public static LayoutLookupSnapshot From(FacilitiesClient.CourseLayoutDTO layout,
        Guid? expectedId, Guid? expectedFacilityId = null)
    {
        if (layout is null || layout.Id == Guid.Empty || layout.FacilityId == Guid.Empty ||
            (expectedId.HasValue && layout.Id != expectedId.Value) ||
            (expectedFacilityId.HasValue && layout.FacilityId != expectedFacilityId.Value) ||
            layout.Segments is null)
            throw new InvalidDataException("The course-layout response is invalid.");
        foreach (var segment in layout.Segments)
        {
            if (segment is null || segment.Id == Guid.Empty ||
                !double.IsFinite(segment.Length) || segment.Length <= 0 ||
                segment.Start is null || segment.End is null ||
                segment.Start.Id == Guid.Empty || segment.End.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(segment.Start.Name) || string.IsNullOrWhiteSpace(segment.End.Name) ||
                segment.Start.TimingPointId == Guid.Empty || segment.End.TimingPointId == Guid.Empty)
                throw new InvalidDataException("The course-layout segment response is invalid.");
        }
        var outline = layout.Outline?.Select(pair => pair?.ToArray() ?? []).ToArray();
        if (outline is not null && VeloTime.Module.Facilities.Interface.Course.LayoutGeometry.Validate(outline) is not null)
            throw new InvalidDataException("The course-layout outline is invalid.");
        var oval = layout.OutlineSource?.Oval;
        return new(layout.Id, layout.FacilityId, layout.Segments
            .OrderBy(segment => segment.Order)
            .Select(segment => new SegmentLookupSnapshot(
                segment.Id,
                segment.Order,
                segment.Length,
                new CoursePointLookupSnapshot(segment.Start.Id, segment.Start.Name, segment.Start.TimingPointId),
                new CoursePointLookupSnapshot(segment.End.Id, segment.End.Name, segment.End.TimingPointId)))
            .ToArray())
        {
            Outline = outline,
            OutlineKind = outline is null ? null : layout.OutlineSource?.Kind,
            OutlineOval = outline is null || oval is null ? null
                : [oval.CentreLongitude, oval.CentreLatitude, oval.HeadingDegrees, oval.BendRadiusMetres, oval.LapLineOffsetMetres]
        };
    }

    public static FacilitiesContract.FacilityDTO ToContract(FacilityLookupSnapshot facility) =>
        new() { Id = facility.Id, Name = facility.Name, TimeZone = facility.TimeZone, LiveTiming = !facility.LiveTimingOff, OpeningDate = facility.OpeningDate, Layouts = facility.LayoutIds.ToList(),
            Latitude = facility.Latitude, Longitude = facility.Longitude, Elevation = facility.Elevation,
            Environment = Enum.TryParse<VeloTime.Module.Facilities.Interface.FacilityEnvironment>(facility.Environment, out var environment) ? environment
                : VeloTime.Module.Facilities.Interface.FacilityEnvironment.Indoor,
            AtmosphericConditions = !facility.AtmosphericConditionsOff, IndoorTemperature = facility.IndoorTemperature,
            IndoorRelativeHumidity = facility.IndoorRelativeHumidity,
            CurrentSport = Enum.TryParse<VeloTime.Module.Facilities.Interface.Sports.SportType>(facility.Sport, out var sport) ? sport
                : VeloTime.Module.Facilities.Interface.Sports.SportProfiles.DefaultSport };

    public static FacilitiesContract.CourseLayoutDTO ToContract(LayoutLookupSnapshot layout) =>
        new()
        {
            Id = layout.Id,
            FacilityId = layout.FacilityId,
            Outline = layout.Outline?.Select(pair => pair.ToArray()).ToArray(),
            OutlineSource = layout.OutlineKind is null ? null : new FacilitiesContract.CourseLayoutOutlineSourceDTO(layout.OutlineKind,
                layout.OutlineOval is { Length: 5 } oval ? new FacilitiesContract.CourseLayoutOvalDTO(oval[0], oval[1], oval[2], oval[3], oval[4]) : null),
            Segments = layout.Segments.Select(segment => new FacilitiesContract.SegmentDTO
            {
                Id = segment.Id,
                Order = segment.Order,
                Length = segment.Length,
                Start = ToContract(segment.Start),
                End = ToContract(segment.End)
            }).ToList()
        };

    private static FacilitiesContract.CoursePointDTO ToContract(CoursePointLookupSnapshot point) =>
        new() { Id = point.Id, Name = point.Name, TimingPointId = point.TimingPointId };
}
