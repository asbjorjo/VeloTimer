using VeloTime.Module.Access.Interface;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Facilities = VeloTime.Module.Facilities.Interface.Data;
using Timing = VeloTime.Module.Timing.Interface.Data;
using System.Text.Json;
using static VeloTime.WebUI.Mud.Services.AdministrationClientCall;

namespace VeloTime.WebUI.Mud.Services;

public sealed class InfrastructureAdministrationService(IFacilitiesClient facilities, ITimingClient timing, WebUiCache cache,
    AgentRegistryTimingClient? registryTiming = null) : IInfrastructureAdministrationService
{
    private ITimingClient RegistryTiming => registryTiming?.Client ?? timing;

    public async Task<IReadOnlyList<Facilities.FacilityDTO>> GetFacilitiesAsync(CancellationToken cancellationToken = default)
    {
        var snapshots = await cache.GetAdminAsync(
            AccessPolicies.References, "admin-facility-list", "facility-snapshot-v2",
            async (IFacilitiesClient factoryClient, CancellationToken token) => await Execute(async () =>
                FacilityLookupSnapshots.Facilities(await factoryClient.ListFacilitiesAsync(cancellationToken: token))),
            [FacilitiesCacheTags.Relationships], cancellationToken);
        return snapshots.Select(FacilityLookupSnapshots.ToContract).OrderBy(facility => facility.Name).ToArray();
    }

    public async Task<IReadOnlyList<Facilities.CourseLayoutDTO>> GetLayoutsAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        // Layout projections include the current timing association. Do not retain them in the
        // WebUI cache: a scheduled boundary can change that mapping without another write.
        await cache.RequirePolicyAsync(AccessPolicies.References, cancellationToken);
        var snapshots = await Execute(async () =>
            FacilityLookupSnapshots.Layouts(await facilities.ListFacilityLayoutsAsync(facilityId, cancellationToken: cancellationToken), facilityId));
        return snapshots.Select(FacilityLookupSnapshots.ToContract).ToArray();
    }
    public Task<Facilities.FacilityDTO> SaveFacilityAsync(Guid? id, Facilities.SaveFacilityRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var body = new SaveFacilityRequest { Name = request.Name, TimeZone = request.TimeZone, LiveTiming = request.LiveTiming,
            OpeningDate = request.OpeningDate is { } opening ? new DateTimeOffset(opening.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null,
            Environment = request.Environment is { } environment ? Enum.Parse<VeloTime.Module.Facilities.Client.FacilityEnvironment>(environment.ToString()) : null,
            AtmosphericConditions = request.AtmosphericConditions, IndoorTemperature = request.IndoorTemperature,
            IndoorRelativeHumidity = request.IndoorRelativeHumidity };
        var response = await cache.WriteAndInvalidateAsync(
            () => id.HasValue ? facilities.UpdateFacilityAsync(id.Value, body, cancellationToken) : facilities.CreateFacilityAsync(body, cancellationToken),
            FacilitiesCacheTags.Relationships, "saving a facility");
        var snapshot = FacilityLookupSnapshots.From(response);
        if (id.HasValue && snapshot.Id != id.Value)
            throw new InvalidDataException("The saved facility has an unexpected ID.");
        return FacilityLookupSnapshots.ToContract(snapshot);
    });
    public Task DeleteFacilityAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        await ExecuteNoContent(() => facilities.DeleteFacilityAsync(id, cancellationToken));
        await cache.InvalidateTagAsync(FacilitiesCacheTags.Relationships, "deleting a facility");
        return true;
    });
    public Task<Facilities.FacilityVisibilitySnapshot> GetFacilityVisibilityAsync(CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        return FacilitySubscriptionMapping.ToContract(await facilities.GetFacilityVisibilityAsync(cancellationToken));
    });
    public Task<Facilities.FacilitySubscriptionDTO> GetFacilitySubscriptionAsync(Guid facilityId, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        return FacilitySubscriptionMapping.ToContract(await facilities.GetFacilitySubscriptionAsync(facilityId, cancellationToken), facilityId);
    });
    public Task<Facilities.FacilitySubscriptionDTO> SetFacilitySubscriptionAsync(Guid facilityId, string feature, Facilities.SetFacilitySubscriptionRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.FacilitySubscriptions, cancellationToken);
        var body = new SetFacilitySubscriptionRequest { Active = request.Active, ValidUntilUtc = request.ValidUntilUtc, Note = request.Note, Version = request.Version };
        return FacilitySubscriptionMapping.ToContract(await facilities.SetFacilitySubscriptionAsync(facilityId, feature, body, cancellationToken), facilityId);
    });
    public Task<Facilities.CourseLayoutDTO> CreateLayoutAsync(Guid facilityId, Facilities.SaveCourseLayoutRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var body = new SaveCourseLayoutRequest { Points = ToClientPoints(request.Points), Segments = ToClientSegments(request.Segments) };
        var response = await cache.WriteAndInvalidateAsync(
            () => facilities.CreateCourseLayoutAsync(facilityId, body, cancellationToken),
            FacilitiesCacheTags.Relationships, "creating a course layout");
        return FacilityLookupSnapshots.ToContract(FacilityLookupSnapshots.From(response, null, facilityId));
    });
    public Task<Facilities.CourseLayoutHistoryDTO> GetLayoutHistoryAsync(Guid facilityId, Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.References, cancellationToken);
        var history = await facilities.GetCourseLayoutHistoryAsync(facilityId, id, cancellationToken);
        if (history is null || history.LayoutId != id || history.Assignments is null || history.Revisions is null ||
            history.Assignments.Any(interval => interval is null || !IsValidInterval(interval.ValidFromUtc, interval.ValidToUtc)) ||
            history.Revisions.Any(revision => revision is null || revision.RevisionId == Guid.Empty || revision.Segments is null ||
                !IsValidInterval(revision.ValidFromUtc, revision.ValidToUtc) || revision.Segments.Any(segment => segment is null)))
            throw new InvalidDataException("The course layout history is invalid.");
        return new Facilities.CourseLayoutHistoryDTO
        {
            LayoutId = history.LayoutId,
            Assignments = history.Assignments.Select(ToContract).ToArray(),
            Revisions = history.Revisions.Select(revision => new Facilities.CourseLayoutRevisionHistoryDTO
            {
                RevisionId = revision.RevisionId,
                ValidFromUtc = revision.ValidFromUtc,
                ValidToUtc = revision.ValidToUtc,
                Segments = revision.Segments.OrderBy(segment => segment.Order).Select(segment => new Facilities.CourseSegmentHistoryDTO
                {
                    Order = segment.Order, StartPointId = segment.StartPointId, EndPointId = segment.EndPointId, Length = segment.Length
                }).ToArray()
            }).ToArray()
        };
    });
    public Task<Facilities.SetCourseLayoutRevisionResponse> SetLayoutRevisionAsync(Guid facilityId, Guid id, Facilities.SetCourseLayoutRevisionRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var body = new VeloTime.Module.Facilities.Client.SetCourseLayoutRevisionRequest
        {
            Points = ToClientPoints(request.Points),
            Segments = ToClientSegments(request.Segments),
            ValidFromUtc = request.ValidFromUtc,
            ValidToUtc = request.ValidToUtc,
            ConfirmationToken = request.ConfirmationToken
        };
        try
        {
            var response = await cache.WriteAndInvalidateAsync(
                () => facilities.SetCourseLayoutRevisionAsync(facilityId, id, body, cancellationToken),
                FacilitiesCacheTags.Relationships, "revising a course layout");
            if (response is null || response.ChangeId.HasValue != response.RevisionId.HasValue ||
                response.ChangeId == Guid.Empty || response.RevisionId == Guid.Empty)
                throw new InvalidDataException("The course layout revision response is invalid.");
            return new Facilities.SetCourseLayoutRevisionResponse(response.ChangeId, response.RevisionId);
        }
        catch (VeloTime.Module.Facilities.Client.ApiException exception) when (exception.StatusCode == 409)
        {
            try
            {
                var preview = exception is VeloTime.Module.Facilities.Client.ApiException<
                    VeloTime.Module.Facilities.Client.CourseLayoutRevisionConflictPreview> { Result: { } result }
                    ? ToContract(result)
                    : JsonSerializer.Deserialize<Facilities.CourseLayoutRevisionConflictPreview>(
                        exception.Response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (preview is not null && preview.Code is "revision-overlap" or "confirmation-stale" &&
                    preview.CourseLayoutId == id && !string.IsNullOrWhiteSpace(preview.ConfirmationToken) &&
                    preview.Overlaps is not null && preview.Overlaps.All(overlap =>
                        overlap is not null && overlap.RevisionId != Guid.Empty &&
                        IsValidInterval(overlap.OverlapValidFromUtc, overlap.OverlapValidToUtc)))
                    throw new CourseLayoutRevisionConflictException(preview, exception);
            }
            catch (JsonException)
            {
                // A malformed structured conflict must remain an explicit upstream failure.
            }
            throw new HttpRequestException("The course layout revision conflict preview could not be read.", exception,
                System.Net.HttpStatusCode.BadGateway);
        }
    });
    public Task<IReadOnlyList<Facilities.FacilitySportAssignmentDTO>> GetFacilitySportsAsync(Guid facilityId, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var assignments = await facilities.GetFacilitySportsAsync(facilityId, cancellationToken)
            ?? throw new InvalidDataException("The facility sports response is missing.");
        return (IReadOnlyList<Facilities.FacilitySportAssignmentDTO>)assignments.Select(ToContract).ToArray();
    });

    public Task<Facilities.SetFacilitySportResponse> SetFacilitySportAsync(Guid facilityId, Facilities.SetFacilitySportRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        // The metric override is not edited here; leaving it out keeps the sport's default.
        var body = new VeloTime.Module.Facilities.Client.SetFacilitySportRequest
        {
            Sport = Enum.Parse<VeloTime.Module.Facilities.Client.SportType>(request.Sport.ToString()),
            ValidFromUtc = request.ValidFromUtc, ValidToUtc = request.ValidToUtc,
            SessionGap = request.SessionGap?.ToString("c", System.Globalization.CultureInfo.InvariantCulture)
        };
        var response = await cache.WriteAndInvalidateAsync(
            () => facilities.SetFacilitySportAsync(facilityId, body, cancellationToken),
            FacilitiesCacheTags.Relationships, "setting a facility sport");
        if (response?.Assignments is null || response.Assignments.Any(a => a is null || !IsValidInterval(a.ValidFromUtc, a.ValidToUtc)))
            throw new InvalidDataException("The facility sport response is invalid.");
        return new Facilities.SetFacilitySportResponse(response.ChangeId, response.Assignments.Select(ToContract).ToArray());
    });

    private static Facilities.FacilitySportAssignmentDTO ToContract(VeloTime.Module.Facilities.Client.FacilitySportAssignmentDTO assignment) => new()
    {
        Sport = Enum.Parse<VeloTime.Module.Facilities.Interface.Sports.SportType>(assignment.Sport.ToString()),
        ValidFromUtc = assignment.ValidFromUtc,
        ValidToUtc = assignment.ValidToUtc,
        SessionGap = string.IsNullOrEmpty(assignment.SessionGap) ? null
            : TimeSpan.Parse(assignment.SessionGap, System.Globalization.CultureInfo.InvariantCulture)
    };

    public Task<Facilities.SetFacilityLayoutAssignmentResponse> SetLayoutAssignmentAsync(Guid facilityId, Guid id, Facilities.SetFacilityLayoutAssignmentRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var body = new VeloTime.Module.Facilities.Client.SetFacilityLayoutAssignmentRequest
        {
            InUse = request.InUse, ValidFromUtc = request.ValidFromUtc, ValidToUtc = request.ValidToUtc
        };
        var response = await cache.WriteAndInvalidateAsync(
            () => facilities.SetFacilityLayoutAssignmentAsync(facilityId, id, body, cancellationToken),
            FacilitiesCacheTags.Relationships, "updating a course layout assignment");
        if (response is null || response.Assignments is null || response.ChangeId == Guid.Empty ||
            response.Assignments.Any(interval => interval is null || !IsValidInterval(interval.ValidFromUtc, interval.ValidToUtc)))
            throw new InvalidDataException("The course layout assignment response is invalid.");
        return new Facilities.SetFacilityLayoutAssignmentResponse(response.ChangeId, response.Assignments.Select(ToContract).ToArray());
    });
    public Task<Facilities.CourseLayoutDTO> SetLayoutOutlineAsync(Guid facilityId, Guid id, Facilities.SetCourseLayoutOutlineRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var body = new VeloTime.Module.Facilities.Client.SetCourseLayoutOutlineRequest
        {
            Outline = request.Outline?.Select(pair => (ICollection<double>)pair.ToList()).ToList(),
            Source = request.Outline is null || request.Source is null ? null : new VeloTime.Module.Facilities.Client.CourseLayoutOutlineSourceDTO
            {
                Kind = request.Source.Kind,
                Oval = request.Source.Oval is not { } oval ? null : new VeloTime.Module.Facilities.Client.CourseLayoutOvalDTO
                {
                    CentreLongitude = oval.CentreLongitude, CentreLatitude = oval.CentreLatitude, HeadingDegrees = oval.HeadingDegrees,
                    BendRadiusMetres = oval.BendRadiusMetres, LapLineOffsetMetres = oval.LapLineOffsetMetres
                }
            }
        };
        var response = await cache.WriteAndInvalidateAsync(
            () => facilities.SetCourseLayoutOutlineAsync(facilityId, id, body, cancellationToken),
            FacilitiesCacheTags.Relationships, "setting a course layout outline");
        return FacilityLookupSnapshots.ToContract(FacilityLookupSnapshots.From(response, id, facilityId));
    });
    public Task<Facilities.FacilityDTO> SetFacilityLocationAsync(Guid facilityId, Facilities.SetFacilityLocationRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        var body = new VeloTime.Module.Facilities.Client.SetFacilityLocationRequest { Latitude = request.Latitude, Longitude = request.Longitude,
            Elevation = request.Elevation };
        var response = await cache.WriteAndInvalidateAsync(
            () => facilities.SetFacilityLocationAsync(facilityId, body, cancellationToken),
            FacilitiesCacheTags.Relationships, "setting a facility location");
        var snapshot = FacilityLookupSnapshots.From(response);
        if (snapshot.Id != facilityId) throw new InvalidDataException("The facility has an unexpected ID.");
        return FacilityLookupSnapshots.ToContract(snapshot);
    });
    private static List<SaveCoursePointRequest> ToClientPoints(IEnumerable<Facilities.SaveCoursePointRequest> points) =>
        points.Select(point => new SaveCoursePointRequest { Id = point.Id, Name = point.Name }).ToList();
    private static List<SaveCourseSegmentRequest> ToClientSegments(IEnumerable<Facilities.SaveCourseSegmentRequest> segments) =>
        segments.Select(segment => new SaveCourseSegmentRequest { Id = segment.Id, StartId = segment.StartId, EndId = segment.EndId, Length = segment.Length }).ToList();
    private static bool IsValidInterval(DateTimeOffset? from, DateTimeOffset? to) =>
        !from.HasValue || !to.HasValue || from.Value < to.Value;
    private static Facilities.EffectiveIntervalDTO ToContract(VeloTime.Module.Facilities.Client.EffectiveIntervalDTO interval) =>
        new() { ValidFromUtc = interval.ValidFromUtc, ValidToUtc = interval.ValidToUtc };
    private static Facilities.CourseLayoutRevisionConflictPreview? ToContract(
        VeloTime.Module.Facilities.Client.CourseLayoutRevisionConflictPreview preview) =>
        preview.Overlaps is null || preview.Overlaps.Any(overlap => overlap is null)
            ? null
            : new(preview.Code, preview.CourseLayoutId, preview.ValidFromUtc, preview.ValidToUtc,
                preview.Overlaps.Select(overlap => new Facilities.CourseLayoutRevisionOverlap(overlap.RevisionId,
                    overlap.ValidFromUtc, overlap.ValidToUtc, overlap.OverlapValidFromUtc, overlap.OverlapValidToUtc,
                    overlap.TotalLength, overlap.SegmentCount)).ToArray(),
                preview.ConfirmationToken);
    public Task DeleteLayoutAsync(Guid facilityId, Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
        await ExecuteNoContent(() => facilities.DeleteCourseLayoutAsync(facilityId, id, cancellationToken));
        await cache.InvalidateTagAsync(FacilitiesCacheTags.Relationships, "deleting a course layout");
        return true;
    });
    public Task SetTimingLinkAsync(Guid pointId, Guid? timingPointId, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.TimingLink, cancellationToken);
        // Intentionally discard the returned CoursePointDTO: this mutation only needs completion,
        // and callers refresh the authoritative current mapping separately after cache invalidation.
        await ExecuteNoContent(() => facilities.SetCoursePointTimingLinkAsync(pointId,
            new SetCoursePointTimingLinkRequest { TimingPointId = timingPointId }, cancellationToken));
        await cache.InvalidateTagAsync(FacilitiesCacheTags.Relationships, "updating a course-point timing link");
        return true;
    });
    public Task<IReadOnlyList<Facilities.CoursePointTimingAssociationSnapshot>> GetCoursePointTimingAssociationsAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.TimingLink, cancellationToken);
        var associations = await facilities.GetCoursePointTimingAssociationsAsync(id, cancellationToken);
        if (associations is null || associations.Any(association =>
                association is null || association.CoursePointId != id || association.TimingPointId == Guid.Empty ||
                (association.ValidFromUtc.HasValue && association.ValidToUtc.HasValue &&
                 association.ValidFromUtc.Value >= association.ValidToUtc.Value)))
            throw new InvalidDataException("The coursepoint timing-association schedule is invalid.");
        return (IReadOnlyList<Facilities.CoursePointTimingAssociationSnapshot>)associations.Select(association =>
            new Facilities.CoursePointTimingAssociationSnapshot(association.TimingPointId, association.CoursePointId,
                association.ValidFromUtc, association.ValidToUtc)).ToArray();
    });
    public Task SetCoursePointTimingAssociationAsync(Guid id, Facilities.SetCoursePointTimingAssociationRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.TimingLink, cancellationToken);
        try
        {
            var body = new VeloTime.Module.Facilities.Client.SetCoursePointTimingAssociationRequest
            {
                TimingPointId = request.TimingPointId,
                ValidFromUtc = request.ValidFromUtc,
                ValidToUtc = request.ValidToUtc,
                ConfirmationToken = request.ConfirmationToken
            };
            var response = await cache.WriteAndInvalidateAsync(
                () => facilities.SetCoursePointTimingAssociationAsync(id, body, cancellationToken),
                FacilitiesCacheTags.Relationships, "updating a course-point timing association");
            if (response is null || response.Changes is null ||
                (response.Changes.Count == 0 ? response.ChangeId.HasValue : !response.ChangeId.HasValue) ||
                response.ChangeId == Guid.Empty || response.Changes.Any(change =>
                    change is null || (change.Before is null && change.After is null)))
                throw new InvalidDataException("The saved timing-association response is invalid.");
        }
        catch (VeloTime.Module.Facilities.Client.ApiException exception) when (exception.StatusCode == 409)
        {
            try
            {
                // NSwag stores a declared 409 body in Result and may leave Response empty.
                // Retain raw-body handling for undeclared/failed-deserialization responses.
                var preview = exception is VeloTime.Module.Facilities.Client.ApiException<
                    VeloTime.Module.Facilities.Client.TimingAssociationConflictPreview> { Result: { } result }
                    ? ToContract(result)
                    : JsonSerializer.Deserialize<Facilities.TimingAssociationConflictPreview>(
                        exception.Response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (preview is not null && preview.Code is "destination-occupied" or "confirmation-stale" &&
                    !string.IsNullOrWhiteSpace(preview.ConfirmationToken) &&
                    preview.Requested is { } requested && requested.CoursePointId == id &&
                    requested.TimingPointId == request.TimingPointId &&
                    NormalizeAssociationBound(requested.ValidFromUtc) == NormalizeAssociationBound(request.ValidFromUtc) &&
                    NormalizeAssociationBound(requested.ValidToUtc) == NormalizeAssociationBound(request.ValidToUtc) &&
                    preview.Conflicts is not null && preview.Conflicts.All(conflict =>
                        conflict is not null && conflict.Association is { } association &&
                        association.CoursePointId != Guid.Empty && association.TimingPointId != Guid.Empty &&
                        (!conflict.OverlapValidFromUtc.HasValue || !conflict.OverlapValidToUtc.HasValue ||
                         conflict.OverlapValidFromUtc.Value < conflict.OverlapValidToUtc.Value)))
                    throw new TimingAssociationConflictException(preview, exception);
            }
            catch (JsonException)
            {
                // A malformed structured conflict must remain an explicit upstream failure.
            }
            throw new HttpRequestException("The timing-association conflict preview could not be read.", exception,
                System.Net.HttpStatusCode.BadGateway);
        }
        return true;
    });
    private static DateTimeOffset? NormalizeAssociationBound(DateTimeOffset? value)
    {
        if (!value.HasValue) return null;
        var utc = value.Value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }

    private static Facilities.TimingAssociationConflictPreview? ToContract(
        VeloTime.Module.Facilities.Client.TimingAssociationConflictPreview preview)
    {
        if (preview.Requested is null || preview.Conflicts is null ||
            preview.Conflicts.Any(conflict => conflict is null || conflict.Association is null))
            return null;
        return new(preview.Code,
            new(preview.Requested.CoursePointId, preview.Requested.TimingPointId,
                preview.Requested.ValidFromUtc, preview.Requested.ValidToUtc),
            preview.Conflicts.Select(conflict => new Facilities.TimingAssociationDestinationConflict(
                new(conflict.Association.TimingPointId, conflict.Association.CoursePointId,
                    conflict.Association.ValidFromUtc, conflict.Association.ValidToUtc),
                conflict.OverlapValidFromUtc, conflict.OverlapValidToUtc)).ToArray(),
            preview.ConfirmationToken);
    }
    public async Task<IReadOnlyList<Timing.InstallationDTO>> GetInstallationsAsync(CancellationToken cancellationToken = default)
    {
        await cache.RequirePolicyAsync(AccessPolicies.References, cancellationToken);
        return await Execute<IReadOnlyList<Timing.InstallationDTO>>(async () =>
            (await timing.ListInstallationsAsync(null, cancellationToken)).Select(ToDto).OrderBy(installation => installation.AgentId).ToList());
    }
    public async Task<IReadOnlyList<Timing.InstallationDTO>> GetManagedInstallationsAsync(Guid? facilityId = null, CancellationToken cancellationToken = default)
    {
        await cache.RequirePolicyAsync(AccessPolicies.TimingView, cancellationToken);
        return await Execute<IReadOnlyList<Timing.InstallationDTO>>(async () =>
            (await timing.ListManagedInstallationsAsync(facilityId is { } id && id != Guid.Empty ? id : null, cancellationToken))
            .Select(ToDto).OrderBy(installation => installation.AgentId).ToList());
    }
    public Task<Timing.InstallationDTO> SaveInstallationAsync(Guid? id, Timing.SaveInstallationRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        var body = new VeloTime.Module.Timing.Client.SaveInstallationRequest { FacilityId = request.FacilityId, AgentId = request.AgentId, TimingSystem = request.TimingSystem, Description = request.Description, AgentType = request.AgentType,
            FacilityValidFromUtc = request.FacilityValidFromUtc is { } from ? new DateTimeOffset(DateTime.SpecifyKind(from.Kind == DateTimeKind.Local ? from.ToUniversalTime() : from, DateTimeKind.Utc)) : null,
            FacilityAppliesToAllHistory = request.FacilityAppliesToAllHistory == true ? true : null,
            FacilityReplacedAssignmentIds = request.FacilityReplacedAssignmentIds?.ToList() };
        var response = id.HasValue ? await timing.UpdateManagedInstallationAsync(id.Value, body, cancellationToken) : await timing.CreateManagedInstallationAsync(body, cancellationToken);
        if (response is null || response.Id == Guid.Empty || (id.HasValue && response.Id != id.Value) ||
            response.FacilityId != (request.FacilityId ?? Guid.Empty))
            throw new InvalidDataException("The saved installation has unexpected entity IDs.");
        return ToDto(response);
    });
    public Task<IReadOnlyList<Timing.InstallationFacilityAssignmentDTO>> GetInstallationFacilityAssignmentsAsync(Guid id, CancellationToken cancellationToken = default) => Execute<IReadOnlyList<Timing.InstallationFacilityAssignmentDTO>>(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        var assignments = await timing.GetInstallationFacilityAssignmentsAsync(id, cancellationToken) ?? throw new InvalidDataException("The facility history is missing.");
        if (assignments.Any(assignment => assignment.InstallationId != id)) throw new InvalidDataException("The facility history belongs to another installation.");
        return assignments.Select(assignment => new Timing.InstallationFacilityAssignmentDTO(assignment.Id, assignment.InstallationId, assignment.FacilityId,
            assignment.ValidFromUtc?.UtcDateTime, assignment.ValidToUtc?.UtcDateTime)).ToList();
    });
    public Task DeleteInstallationAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () => { await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken); await ExecuteNoContent(() => RegistryTiming.DeleteManagedInstallationAsync(id, cancellationToken)); return true; });
    public Task<Timing.EnrollmentCodeDTO> IssueAgentEnrollmentCodeAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return ToDto(await timing.IssueAgentEnrollmentCodeAsync(id, cancellationToken));
    });
    public Task<Timing.InstallationDTO> RevokeAgentAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return ToDto(await timing.RevokeAgentAsync(id, cancellationToken));
    });
    public Task<Timing.EnrollmentCodeDTO> ReactivateAgentAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return ToDto(await timing.ReactivateAgentAsync(id, cancellationToken));
    });
    // Registry access answers carry no free-form JSON, but reading them with System.Text.Json keeps the shared DTOs as they are.
    public Task<Timing.AgentRegistryAccessDTO> GetAgentRegistryAccessAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return await RegistryTiming.SendSystemTextJsonAsync<Timing.AgentRegistryAccessDTO>(HttpMethod.Get, RegistryAccessPath(id), null, cancellationToken);
    });
    public Task<Timing.AgentRegistryPasswordDTO> IssueAgentRegistryPasswordAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return await RegistryTiming.SendSystemTextJsonAsync<Timing.AgentRegistryPasswordDTO>(HttpMethod.Post, RegistryAccessPath(id) + "/password", null, cancellationToken);
    });
    public Task RevokeAgentRegistryAccessAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        await ExecuteNoContent(() => RegistryTiming.RevokeAgentRegistryAccessAsync(id, cancellationToken));
        return true;
    });
    private static string RegistryAccessPath(Guid id) => $"api/timing/admin/installations/{id}/registry-access";
    public Task RefreshInstallationCapabilitiesAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () => { await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken); await ExecuteNoContent(() => timing.RefreshInstallationCapabilitiesAsync(id, cancellationToken)); return true; });
    public Task<Timing.AgentConfigurationDTO> GetAgentConfigurationAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Timing, cancellationToken);
        return await timing.SendSystemTextJsonAsync<Timing.AgentConfigurationDTO>(HttpMethod.Get, ConfigurationPath(id), null, cancellationToken);
    });
    public Task<Timing.AgentConfigurationVersionDTO> SaveAgentConfigurationAsync(Guid id, Timing.SaveAgentConfigurationRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Timing, cancellationToken);
        try
        {
            return await timing.SendSystemTextJsonAsync<Timing.AgentConfigurationVersionDTO>(HttpMethod.Put, ConfigurationPath(id), request, cancellationToken);
        }
        catch (VeloTime.Module.Timing.Client.ApiException exception) when (exception.StatusCode == 422)
        {
            throw new HttpRequestException(string.Join("\n", ValidationErrors(exception.Response)), exception, System.Net.HttpStatusCode.UnprocessableEntity);
        }
    });
    public Task<IReadOnlyList<Timing.AgentConfigurationVersionDTO>> GetAgentConfigurationVersionsAsync(Guid id, CancellationToken cancellationToken = default) => Execute<IReadOnlyList<Timing.AgentConfigurationVersionDTO>>(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Timing, cancellationToken);
        return await timing.SendSystemTextJsonAsync<List<Timing.AgentConfigurationVersionDTO>>(HttpMethod.Get, ConfigurationPath(id) + "/versions", null, cancellationToken);
    });
    public Task<IReadOnlyList<string>> GetAgentTypesAsync(CancellationToken cancellationToken = default) => Execute<IReadOnlyList<string>>(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return (await timing.ListAgentTypesAsync(cancellationToken)).ToList();
    });

    // Agent settings are free-form JSON: the generated Newtonsoft client would round numbers to double and turn date-like
    // strings into dates, so these calls read and write the shared DTOs with System.Text.Json.
    private static string ConfigurationPath(Guid id) => $"api/timing/admin/installations/{id}/configuration";

    /// <summary>The problems of a 422 validation response (<c>errors</c>, every field), or a generic line.</summary>
    internal static List<string> ValidationErrors(string? response)
    {
        try
        {
            using var document = JsonDocument.Parse(response ?? "");
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Object)
            {
                var lines = errors.EnumerateObject().Where(field => field.Value.ValueKind == JsonValueKind.Array)
                    .SelectMany(field => field.Value.EnumerateArray()).Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!).ToList();
                if (lines.Count > 0) return lines;
            }
        }
        catch (JsonException) { }
        return ["The configuration is not valid."];
    }
    public Task<IReadOnlyList<Timing.PassingReplayRequestDTO>> GetPassingReplaysAsync(Guid installationId, CancellationToken cancellationToken = default) => Execute<IReadOnlyList<Timing.PassingReplayRequestDTO>>(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        return (await timing.ListPassingReplaysAsync(installationId, null, cancellationToken)).Select(ToDto).ToList();
    });
    public Task<Timing.PassingReplayRequestDTO> RequestPassingReplayAsync(Guid installationId, Timing.CreatePassingReplayRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        var body = new VeloTime.Module.Timing.Client.CreatePassingReplayRequest
        {
            Mode = request.Mode, FromUtc = new DateTimeOffset(DateTime.SpecifyKind(request.FromUtc, DateTimeKind.Utc)),
            ToUtc = new DateTimeOffset(DateTime.SpecifyKind(request.ToUtc, DateTimeKind.Utc)), LoopIds = request.LoopIds, Note = request.Note
        };
        return ToDto(await timing.CreatePassingReplayAsync(installationId, body, cancellationToken));
    });
    public Task<Timing.TimingPointDTO> SaveTimingPointAsync(Guid installationId, Guid? id, Timing.SaveTimingPointRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken);
        var body = new VeloTime.Module.Timing.Client.SaveTimingPointRequest { SystemId = request.SystemId, Description = request.Description };
        var response = id.HasValue ? await timing.UpdateTimingPointAsync(installationId, id.Value, body, cancellationToken) : await timing.CreateTimingPointAsync(installationId, body, cancellationToken);
        if (response is null || response.Id == Guid.Empty || (id.HasValue && response.Id != id.Value))
            throw new InvalidDataException("The saved timing point has an unexpected entity ID.");
        return ToDto(response);
    });
    public Task DeleteTimingPointAsync(Guid installationId, Guid id, CancellationToken cancellationToken = default) => Execute(async () => { await cache.RequirePolicyAsync(AccessPolicies.Installations, cancellationToken); await ExecuteNoContent(() => timing.DeleteTimingPointAsync(installationId, id, cancellationToken)); return true; });

    private static Facilities.FacilityDTO ToDto(VeloTime.Module.Facilities.Client.FacilityDTO facility) => new() { Id = facility.Id, Name = facility.Name, TimeZone = facility.TimeZone, Layouts = facility.Layouts.ToList() };
    private static Facilities.CoursePointDTO ToDto(VeloTime.Module.Facilities.Client.CoursePointDTO point) => new() { Id = point.Id, Name = point.Name, TimingPointId = point.TimingPointId };
    private static Facilities.CourseLayoutDTO ToDto(VeloTime.Module.Facilities.Client.CourseLayoutDTO layout) =>
        FacilityLookupSnapshots.ToContract(FacilityLookupSnapshots.From(layout));
    private static Timing.InstallationDTO ToDto(VeloTime.Module.Timing.Client.InstallationDTO installation)
    {
        // FacilityId is Guid.Empty for an unassigned installation, such as one a new agent just created; the UI shows it as Unassigned.
        if (installation is null || installation.Id == Guid.Empty ||
            installation.TimingSystem is null || string.IsNullOrWhiteSpace(installation.TimingSystem.Name) ||
            installation.TimingPoints is null)
            throw new InvalidDataException("The installation response is invalid.");
        return new()
        {
            Id = installation.Id, AgentId = installation.AgentId, FacilityId = installation.FacilityId, Description = installation.Description,
            AgentStatus = string.IsNullOrEmpty(installation.AgentStatus) ? "Pending" : installation.AgentStatus,
            EnrollmentCodeExpiresAtUtc = installation.EnrollmentCodeExpiresAtUtc?.UtcDateTime,
            AgentTokenFetchedAtUtc = installation.AgentTokenFetchedAtUtc?.UtcDateTime,
            LastSeen = installation.LastSeen?.UtcDateTime, TimingSystem = new Timing.TimingSystemDTO { Name = installation.TimingSystem.Name },
            TimingPoints = installation.TimingPoints.Select(ToDto).ToList(),
            AgentType = installation.AgentType,
            Capabilities = ToDto(installation.Capabilities)
        };
    }
    private static Timing.EnrollmentCodeDTO ToDto(VeloTime.Module.Timing.Client.EnrollmentCodeDTO code) =>
        code is null || string.IsNullOrWhiteSpace(code.Code) || string.IsNullOrWhiteSpace(code.AgentId)
            ? throw new InvalidDataException("The enrollment code response is invalid.")
            : new() { AgentId = code.AgentId, Code = code.Code, ExpiresAtUtc = code.ExpiresAtUtc.UtcDateTime, ApiUrl = code.ApiUrl };
    private static Timing.PassingReplayRequestDTO ToDto(VeloTime.Module.Timing.Client.PassingReplayRequestDTO replay)
    {
        if (replay is null || replay.RequestId == Guid.Empty) throw new InvalidDataException("The passing replay response is invalid.");
        return new()
        {
            RequestId = replay.RequestId, InstallationId = replay.InstallationId, AgentId = replay.AgentId ?? "", Mode = replay.Mode ?? "",
            FromUtc = replay.FromUtc.UtcDateTime, ToUtc = replay.ToUtc.UtcDateTime, LoopIds = (replay.LoopIds ?? []).ToList(),
            RequestedByUserId = replay.RequestedByUserId, Note = replay.Note, CreatedAt = replay.CreatedAt.UtcDateTime,
            ExpiresAt = replay.ExpiresAt.UtcDateTime, State = replay.State ?? "", Reason = replay.Reason,
            StatusReportedAt = replay.StatusReportedAt?.UtcDateTime, UpdatedAt = replay.UpdatedAt.UtcDateTime,
            Read = replay.Read, Published = replay.Published, NewInAgentStore = replay.NewInAgentStore, AgentRejected = replay.AgentRejected,
            AgentRejectReasons = (replay.AgentRejectReasons ?? []).Where(r => r is not null)
                .Select(r => new Timing.PassingReplayRejectReasonDTO { Reason = r.Reason ?? "", Count = r.Count }).ToList(),
            Recorded = replay.Recorded, Duplicate = replay.Duplicate, Conflict = replay.Conflict, Rejected = replay.Rejected
        };
    }
    private static Timing.AgentCapabilitiesDTO? ToDto(VeloTime.Module.Timing.Client.AgentCapabilitiesDTO? report) => report is null ? null : new()
    {
        ReportedAtUtc = report.ReportedAtUtc.UtcDateTime, AgentType = report.AgentType ?? "", AgentVersion = report.AgentVersion ?? "",
        ControlProtocolVersion = report.ControlProtocolVersion,
        Capabilities = (report.Capabilities ?? []).Select(capability => new Timing.AgentCapabilityDTO
        {
            Name = capability.Name ?? "",
            PassingReplay = capability.PassingReplay is not { } replay ? null : new Timing.PassingReplayCapabilityDTO
            {
                Mode = replay.Mode ?? "", OldestAvailableUtc = replay.OldestAvailableUtc?.UtcDateTime,
                MaxRangeSeconds = replay.MaxRangeSeconds, SupportsLoopFilter = replay.SupportsLoopFilter,
                Loops = replay.Loops?.Where(loop => loop is not null).Select(loop => new Timing.PassingReplayLoopCapabilityDTO
                {
                    LoopId = loop.LoopId ?? "", Available = loop.Available, OldestAvailableUtc = loop.OldestAvailableUtc?.UtcDateTime
                }).ToList()
            }
        }).ToList()
    };
    private static Timing.TimingPointDTO ToDto(VeloTime.Module.Timing.Client.TimingPointDTO point)
    {
        if (point is null || point.Id == Guid.Empty)
            throw new InvalidDataException("The timing-point response is invalid.");
        return new() { Id = point.Id, Description = point.Description, SystemId = point.SystemId };
    }
}