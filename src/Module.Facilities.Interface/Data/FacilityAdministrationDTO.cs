namespace VeloTime.Module.Facilities.Interface.Data;

/// <param name="TimeZone">Required IANA time zone id, for example Europe/Oslo.</param>
/// <param name="LiveTiming">Whether riders and coaches may follow live times from this facility. Left out, a new
/// facility has it on and an update keeps the current setting.</param>
/// <param name="OpeningDate">The official opening as a local date at the facility. Null or left out: no opening date
/// (always open), so an update without it clears it.</param>
public sealed record SaveFacilityRequest(string Name, string TimeZone, bool? LiveTiming = null, DateOnly? OpeningDate = null);
public sealed record SaveCoursePointRequest(Guid Id, string Name);
public sealed record SaveCourseSegmentRequest(Guid Id, Guid StartId, Guid EndId, double Length);
public sealed record SaveCourseLayoutRequest(IReadOnlyList<SaveCoursePointRequest> Points, IReadOnlyList<SaveCourseSegmentRequest> Segments);
public sealed record SetCoursePointTimingLinkRequest(Guid? TimingPointId);