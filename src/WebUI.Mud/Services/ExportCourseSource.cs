using VeloTime.Module.Export;
using VeloTime.Module.Facilities.Client;
using CourseSegmentHistoryDTO = VeloTime.Module.Facilities.Interface.Data.CourseSegmentHistoryDTO;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>A facility's layouts for exported activities: map positions (docs/track-map-plan.md) and lap lines.</summary>
public interface IExportCourseSource
{
    /// <summary>The facility's layout outlines and revisions; <see cref="ExportCourse.Empty"/> when they can't be read,
    /// so the export goes out without positions, and with laps counted from the first passing, rather than failing.</summary>
    Task<ExportCourse> GetAsync(Guid facilityId, CancellationToken cancellationToken = default);
}

/// <summary>Reads the facility's course history from Facilities.</summary>
public sealed class FacilitiesExportCourseSource(IFacilitiesClient facilities, ILogger<FacilitiesExportCourseSource> logger) : IExportCourseSource
{
    public async Task<ExportCourse> GetAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        try
        {
            var history = await facilities.GetFacilityCourseHistoryAsync(facilityId, cancellationToken);
            return new ExportCourse(history.Layouts.Select(layout =>
                new ExportCourseLayout(layout.LayoutId, layout.Outline?.Select(point => point.ToArray()).ToList(),
                    layout.Revisions.Select(revision => new ExportCourseRevision(revision.ValidFromUtc, revision.ValidToUtc,
                        revision.Segments.Select(segment => new CourseSegmentHistoryDTO
                        {
                            Order = segment.Order, StartPointId = segment.StartPointId, EndPointId = segment.EndPointId, Length = segment.Length
                        }).ToList())).ToList(),
                    layout.Assignments.Select(assignment => new ExportCourseAssignment(assignment.ValidFromUtc, assignment.ValidToUtc)).ToList())));
        }
        // Any failure reading the course (API errors, resilience timeouts and open circuits included) exports without
        // positions; only the caller's own cancellation propagates.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not read the course of facility {FacilityId}; exporting without positions, with laps from the first passing", facilityId);
            return ExportCourse.Empty;
        }
    }
}
