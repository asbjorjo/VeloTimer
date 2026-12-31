using System.Globalization;
using System.Net;
using VeloTime.Module.Export.Service;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Client;
using Contracts = VeloTime.Module.Statistics.Interface.Data;
using CourseSegmentHistoryDTO = VeloTime.Module.Facilities.Interface.Data.CourseSegmentHistoryDTO;

namespace VeloTime.Module.Export.Api;

/// <summary>
/// Reads a rider's session from Statistics with the Export service client (<c>velotime.export.api</c>, realm role
/// <c>export-api</c>), and the facility's name and map from Facilities (docs/session-export-plan.md, phase 3). The
/// session's device data comes along for the merged export (api/export-contract.md "Device data"): a 404 there means no
/// device data (the session read decides whether the session is gone); any other failure throws, so the worker retries. The conditions during the session ("Conditions") are read the same way,
/// but on the last attempt the session goes without them rather than not at all.
/// </summary>
internal sealed class StatisticsExportSessionSource(IStatisticsClient statistics, IFacilitiesClient facilities,
    ILogger<StatisticsExportSessionSource> logger) : IExportSessionSource
{
    public async Task<ExportSessionData?> GetAsync(Guid riderId, Guid sessionId, bool lastAttempt, CancellationToken cancellationToken)
    {
        Contracts.RiderSessionDetailDTO detail;
        Contracts.RiderSessionSamplesDTO samples;
        try
        {
            detail = Map(await statistics.GetRidingSessionForExportAsync(riderId, sessionId, cancellationToken));
            samples = Map(await statistics.ListRidingSessionSamplesForExportAsync(riderId, sessionId, cancellationToken));
        }
        // Gone (merged into another session, or no longer the rider's). A 402 (facility hidden) can also be a passing
        // Facilities outage, so it throws and the worker tries again with backoff before giving up.
        catch (Statistics.Client.ApiException exception) when (exception.StatusCode is (int)HttpStatusCode.NotFound)
        {
            return null;
        }
        Contracts.SessionDeviceDataDTO? device;
        try
        {
            device = Map(await statistics.GetRidingSessionDeviceDataForExportAsync(riderId, sessionId, cancellationToken));
        }
        catch (Statistics.Client.ApiException exception) when (exception.StatusCode is (int)HttpStatusCode.NotFound)
        {
            device = null;
        }
        Contracts.RiderSessionConditionsDTO? conditions;
        var conditionsUnread = false;
        try
        {
            conditions = Map(await statistics.GetRidingSessionConditionsForExportAsync(riderId, sessionId, cancellationToken));
        }
        // No conditions hour for the session, or a Statistics release from before this route.
        catch (Statistics.Client.ApiException exception) when (exception.StatusCode is (int)HttpStatusCode.NotFound)
        {
            conditions = null;
        }
        catch (Exception exception) when (lastAttempt && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not read the conditions of session {SessionId}; exporting it without them", sessionId);
            conditions = null;
            conditionsUnread = true;
        }
        var facilityId = detail.Session.FacilityId;
        string? name = null;
        try
        {
            name = (await facilities.GetFacilityAsync(facilityId, cancellationToken))?.Name;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The title then leaves the facility out rather than the session waiting.
            logger.LogWarning(exception, "Could not read facility {FacilityId} for an automatic export title", facilityId);
        }
        return new ExportSessionData(detail, samples, name, await CourseAsync(facilityId, cancellationToken), device, conditions, conditionsUnread);
    }

    // The generated client's wire types to the contracts the activity builder reads (as the WebUI's RiderSessionService).
    // Bests are not needed: the description is built from the summary and samples.
    private static Contracts.RiderSessionDetailDTO Map(RiderSessionDetailDTO detail)
    {
        var session = detail.Session;
        return new(new Contracts.RiderSessionSummaryDTO(session.Id, session.FacilityId, session.TimeStart, session.TimeEnd,
            Duration(session.TimeOnTrack), Duration(session.MovingTime), session.DistanceMetres, session.AverageSpeed, session.MaxSpeed,
            session.ValidEntryCount, session.Items.Select(item => new Contracts.RiderSessionItemDTO(item.StatisticsItemId, item.Name, item.IsLap)).ToList(),
            string.IsNullOrEmpty(session.Sport) ? "TrackCycling" : session.Sport, session.ClosesAt), []);
    }

    private static Contracts.RiderSessionSamplesDTO Map(RiderSessionSamplesDTO samples) => new(samples.Samples.Select(sample =>
        new Contracts.RiderSessionSampleDTO(sample.TimeStart, sample.TimeEnd, Duration(sample.Duration), sample.DistanceMetres, sample.Speed,
            sample.ClosedLoopDistanceMetres, sample.CourseLayoutId, sample.CoursePointStartId, sample.CoursePointEndId)).ToList(), samples.Truncated);

    private static Contracts.SessionDeviceDataDTO Map(SessionDeviceDataDTO device) => new(
        device.Recordings.Select(r => new Contracts.DeviceRecordingDTO(r.Id, r.Source, r.DeviceName, r.TimeStart, r.TimeEnd, r.UploadedAt,
            r.SpeedAvailable)).ToList(),
        device.Samples.Select(s => new Contracts.DeviceSampleDTO(s.Time, s.DistanceMetres, s.Speed, s.HeartRate, s.Power, s.Cadence, s.Temperature)).ToList(),
        device.Sets.Select(s => new Contracts.DeviceSetDTO(s.Start, s.End, s.ExtraDistanceRatio)).ToList());

    private static Contracts.RiderSessionConditionsDTO Map(RiderSessionConditionsDTO c) => new(c.SessionId, c.FacilityId, c.Environment,
        c.Hours, c.AirDensity, c.AirDensityMin, c.AirDensityMax, c.AirDensityEstimated, c.AirDensityReference, c.Pressure, c.Temperature,
        c.RelativeHumidity, c.TemperatureSource, c.OutsideTemperature, c.OutsideRelativeHumidity);

    // NSwag carries TimeSpan as the invariant "c" string.
    private static TimeSpan Duration(string? value) =>
        TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var duration) && duration >= TimeSpan.Zero
            ? duration : throw new InvalidDataException("A session duration was missing or invalid.");

    /// <summary>As the WebUI's FacilitiesExportCourseSource: no positions rather than a failed export.</summary>
    private async Task<ExportCourse> CourseAsync(Guid facilityId, CancellationToken cancellationToken)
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
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not read the course of facility {FacilityId}; exporting without positions, with laps from the first passing", facilityId);
            return ExportCourse.Empty;
        }
    }
}
