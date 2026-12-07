using System.Globalization;
using VeloTime.Module.Facilities.Client;
using SportType = VeloTime.Module.Facilities.Interface.Sports.SportType;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>
/// Reads a facility's whole course history from Facilities in one call. Shared by the recompute
/// (<c>HttpStatisticsConfigurationSource</c>) and the Statistics API, which resolves each facility's lap from it
/// (<see cref="FacilityLaps"/>).
/// </summary>
public static class FacilityCourseHistorySource
{
    /// <summary>The facility's layouts, timing associations and sports; a missing facility has none.</summary>
    public static async Task<FacilityCourseHistory> ReadAsync(IFacilitiesClient facilities, Guid facilityId,
        CancellationToken cancellationToken)
    {
        try
        {
            var history = await facilities.GetFacilityCourseHistoryAsync(facilityId, cancellationToken);
            return new()
            {
                FacilityId = facilityId,
                Layouts = history.Layouts.Select(layout => new CourseLayoutVersion
                {
                    LayoutId = layout.LayoutId,
                    Assignments = layout.Assignments.Select(assignment => new EffectiveVersion
                    {
                        ValidFromUtc = assignment.ValidFromUtc?.UtcDateTime, ValidToUtc = assignment.ValidToUtc?.UtcDateTime
                    }).ToList(),
                    Revisions = layout.Revisions.Select(revision => new CourseLayoutRevisionVersion
                    {
                        RevisionId = revision.RevisionId,
                        ValidFromUtc = revision.ValidFromUtc?.UtcDateTime,
                        ValidToUtc = revision.ValidToUtc?.UtcDateTime,
                        Segments = revision.Segments.Select(segment => new CourseSegmentVersion
                        {
                            Order = segment.Order, StartPointId = segment.StartPointId, EndPointId = segment.EndPointId,
                            Length = segment.Length
                        }).ToList()
                    }).ToList()
                }).ToList(),
                Associations = history.Associations.Select(association => new TimingAssociationVersion
                {
                    TimingPointId = association.TimingPointId,
                    CoursePointId = association.CoursePointId,
                    ValidFromUtc = association.ValidFromUtc?.UtcDateTime,
                    ValidToUtc = association.ValidToUtc?.UtcDateTime
                }).ToList(),
                // Empty from a Facilities release before sport assignments: every instant is then the default sport.
                Sports = (history.Sports ?? []).Select(sport => new SportVersion
                {
                    Sport = Enum.Parse<SportType>(sport.Sport.ToString()),
                    SessionGap = string.IsNullOrEmpty(sport.SessionGap) ? null : TimeSpan.Parse(sport.SessionGap, CultureInfo.InvariantCulture),
                    ValidFromUtc = sport.ValidFromUtc?.UtcDateTime,
                    ValidToUtc = sport.ValidToUtc?.UtcDateTime
                }).ToList()
            };
        }
        catch (ApiException exception) when (exception.StatusCode == 404)
        {
            return new() { FacilityId = facilityId };
        }
    }
}
