using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's own device recordings (FIT files from a head unit or watch) lined up with VeloTime's passings
/// (api/device-recording-contract.md). A recording belongs to the rider and is found by time overlap with the session
/// being read; calibration and pinning run on every read against the session's current samples, so a recompute never
/// leaves a recording stale. The rider uploads and deletes; the rider or a coach with <c>rider.view</c> reads. Device
/// data is kept out of the MCP server: no route here accepts personal access tokens.
/// </summary>
internal static class DeviceRecordingEndpoints
{
    /// <summary>The largest FIT file accepted (10 MB).</summary>
    internal const long MaxFileBytes = 10 * 1024 * 1024;
    /// <summary>Records this close to one of the rider's sessions are stored; the rest of the file is discarded.</summary>
    internal static readonly TimeSpan SessionMargin = TimeSpan.FromMinutes(10);
    /// <summary>Device records read around a session on top of its window, for the clock offset search.</summary>
    private static readonly TimeSpan OffsetMargin = TimeSpan.FromSeconds(DeviceCalibration.SearchSeconds + DeviceCalibration.MaxDeviceGapSeconds);

    internal static void MapDeviceRecordingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapPost("/sessions/{id:guid}/device-recordings", Upload).WithName("UploadOwnDeviceRecording")
            .WithSummary("Upload a FIT file from the signed-in rider's device for one of their sessions (multipart part 'file', at most 10 MB); the part overlapping their sessions (±10 minutes) is stored, the same file again returns the existing recording")
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxFileBytes + 64 * 1024))
            .WithFormOptions(multipartBodyLengthLimit: MaxFileBytes + 64 * 1024)
            .Produces<DeviceRecordingDTO>(StatusCodes.Status201Created)
            .Produces<DeviceRecordingDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        me.MapGet("/sessions/{id:guid}/device-data", Get).WithName("GetOwnSessionDeviceData")
            .WithSummary("Get the signed-in rider's device recordings overlapping one of their sessions, their samples pinned to the passings and the distance over the measuring line per set")
            .Produces<SessionDeviceDataDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        me.MapDelete("/device-recordings/{recordingId:guid}", Delete).WithName("DeleteOwnDeviceRecording")
            .WithSummary("Delete one of the signed-in rider's device recordings")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // Not on the /riders/{riderId} group of RiderSessionEndpoints: that group accepts mcp:read personal tokens, and
        // device data stays out of the MCP server.
        var rider = endpoints.MapGroup("/riders/{riderId:guid}/riding-sessions").RequireAuthorization().WithTags(["RiderSessions"]);
        rider.MapGet("{id:guid}/device-data", RiderGet).WithName("GetRiderSessionDeviceData")
            .WithSummary("Get a rider's device recordings overlapping one of their sessions, pinned to the passings (the rider themself or their coach; not open to personal access tokens)")
            .Produces<SessionDeviceDataDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
    }

    private static async Task<Results<Created<DeviceRecordingDTO>, Ok<DeviceRecordingDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Upload(
        Guid id, IFormFile? file, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (file is null || file.Length == 0)
            return Problem(StatusCodes.Status400BadRequest, DeviceRecordingProblems.Unreadable, "Unreadable device file",
                "Send the device's FIT file as the multipart part 'file'.");
        if (file.Length > MaxFileBytes)
            return Problem(StatusCodes.Status413PayloadTooLarge, DeviceRecordingProblems.TooLarge, "Device file too large",
                $"The FIT file may be at most {MaxFileBytes / (1024 * 1024)} MB.");

        byte[] content;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream((int)file.Length))
        {
            await stream.CopyToAsync(buffer, cancellationToken);
            content = buffer.ToArray();
        }
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        if (await ExistingAsync(storage, rider, hash, cancellationToken) is { } existing)
            return TypedResults.Ok(await DtoAsync(storage, existing, session, cancellationToken));

        if (DeviceFitReader.Read(content) is not { } device)
            return Problem(StatusCodes.Status400BadRequest, DeviceRecordingProblems.Unreadable, "Unreadable device file",
                "The file is not a FIT activity with record messages.");
        var first = device.Records[0].Time;
        var last = device.Records[^1].Time;
        if (first > session.TimeEnd || last < session.TimeStart)
            return Problem(StatusCodes.Status422UnprocessableEntity, DeviceRecordingProblems.NoOverlap, "Device file does not overlap the session",
                "The file's records do not overlap the session.");

        // Store only the records near any of the rider's sessions (not only this one): one file can cover several.
        var (from, to) = (first - SessionMargin, last + SessionMargin);
        var windows = await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All)
            .Where(s => s.TimeStart <= to && s.TimeEnd >= from)
            .Select(s => new { s.TimeStart, s.TimeEnd })
            .ToListAsync(cancellationToken);
        var kept = device.Records
            .Where(r => windows.Any(w => r.Time >= w.TimeStart - SessionMargin && r.Time <= w.TimeEnd + SessionMargin))
            .ToList();
        var recording = new DeviceRecording
        {
            Id = Guid.NewGuid(),
            UserId = rider,
            Source = DeviceRecordingSources.Upload,
            DeviceName = device.DeviceName,
            TimeStart = kept[0].Time,
            TimeEnd = kept[^1].Time,
            UploadedAt = clock.GetUtcNow().UtcDateTime,
            ContentHash = hash,
        };
        recording.Samples.AddRange(kept.Select(r => new DeviceSample
        {
            RecordingId = recording.Id,
            Time = r.Time,
            DistanceMetres = r.DistanceMetres,
            Speed = r.Speed,
            HeartRate = (short?)r.HeartRate,
            Power = r.Power,
            Cadence = (short?)r.Cadence,
        }));
        storage.Add(recording);
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same file uploaded concurrently: the other request stored it.
            storage.ChangeTracker.Clear();
            if (await ExistingAsync(storage, rider, hash, cancellationToken) is { } stored)
                return TypedResults.Ok(await DtoAsync(storage, stored, session, cancellationToken));
            throw;
        }
        storage.ChangeTracker.Clear();
        return TypedResults.Created($"/api/statistics/me/sessions/{session.Id}/device-data",
            await DtoAsync(storage, recording, session, cancellationToken));
    }

    private static async Task<Results<Ok<SessionDeviceDataDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Get(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await DataOf(rider, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<SessionDeviceDataDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderGet(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await DataOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Delete(
        Guid recordingId, ClaimsPrincipal user, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        if (!await storage.Set<DeviceRecording>().AnyAsync(r => r.Id == recordingId && r.UserId == rider, cancellationToken))
            return TypedResults.NotFound();
        // The foreign key cascades too; deleting the samples first does not rely on it.
        await storage.Set<DeviceSample>().Where(s => s.RecordingId == recordingId).ExecuteDeleteAsync(cancellationToken);
        await storage.Set<DeviceRecording>().Where(r => r.Id == recordingId && r.UserId == rider).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<SessionDeviceDataDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> DataOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();

        var recordings = await Overlapping(storage, rider, session).ToListAsync(cancellationToken);
        if (recordings.Count == 0) return TypedResults.Ok(new SessionDeviceDataDTO([], [], []));
        var (sets, calibrated) = await CalibrateAsync(storage, session, recordings, cancellationToken);

        // Where recordings overlap each other, the latest upload wins for its seconds (on the session's clock).
        var bySecond = new SortedDictionary<long, PinnedSample>();
        foreach (var (_, result) in calibrated)
            foreach (var sample in result.Samples)
                bySecond[sample.Time.Ticks / TimeSpan.TicksPerSecond] = sample;
        var samples = bySecond.Values
            .Select(s => new DeviceSampleDTO(RiderSessionEndpoints.Utc(s.Time), s.DistanceMetres, s.Speed, s.HeartRate, s.Power, s.Cadence))
            .ToList();
        var setDtos = sets.Select((set, index) => new DeviceSetDTO(RiderSessionEndpoints.Utc(set.Start), RiderSessionEndpoints.Utc(set.End),
                calibrated.Select(c => c.Result.ExtraDistanceRatios[index]).LastOrDefault(r => r is not null)))
            .ToList();
        return TypedResults.Ok(new SessionDeviceDataDTO(
            calibrated.Select(c => Dto(c.Recording, c.Result.SpeedAvailable)).ToList(), samples, setDtos));
    }

    /// <summary>The rider's recordings overlapping the session, oldest upload first.</summary>
    private static IQueryable<DeviceRecording> Overlapping(StatisticsDbContext storage, Guid rider, RidingSession session) =>
        storage.Set<DeviceRecording>().AsNoTracking()
            .Where(r => r.UserId == rider && r.TimeStart <= session.TimeEnd && r.TimeEnd >= session.TimeStart)
            .OrderBy(r => r.UploadedAt).ThenBy(r => r.Id);

    /// <summary>
    /// Calibrates each recording against the session's current samples: the sets as <c>/sets</c> splits them, and the lap as
    /// the session's most common closed-loop length.
    /// </summary>
    private static async Task<(List<SessionSet> Sets, List<(DeviceRecording Recording, DeviceCalibrationResult Result)> Calibrated)> CalibrateAsync(
        StatisticsDbContext storage, RidingSession session, IReadOnlyList<DeviceRecording> recordings, CancellationToken cancellationToken)
    {
        var rows = await storage.Set<Sample>().AsNoTracking().Where(s => s.SessionId == session.Id)
            .OrderBy(s => s.TimeStart).ThenBy(s => s.Id).Take(RiderSessionSets.MaxSamples)
            .Select(s => new { s.TimeStart, s.TimeEnd, s.Duration, s.Distance, s.Speed, s.ClosedLoopDistanceMetres })
            .ToListAsync(cancellationToken);
        var sets = RiderSessionSets.Build(rows.Select(s => new RiderSessionSets.SampleRow(s.TimeStart, s.TimeEnd, s.Duration, s.Distance, s.Speed)).ToList(),
                [], truncated: false).Sets
            .Select(set => new SessionSet(set.Start.UtcDateTime, set.End.UtcDateTime))
            .ToList();
        var lap = rows.Where(s => s.ClosedLoopDistanceMetres is > 0).GroupBy(s => s.ClosedLoopDistanceMetres!.Value)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (double?)g.Key).FirstOrDefault();
        var intervals = rows.Select(s => new TimingInterval(Utc(s.TimeStart), Utc(s.TimeEnd), s.Distance)).ToList();

        var (from, to) = (session.TimeStart - OffsetMargin, session.TimeEnd + OffsetMargin);
        var ids = recordings.Select(r => r.Id).ToArray();
        var records = (await storage.Set<DeviceSample>().AsNoTracking()
                .Where(s => ids.Contains(s.RecordingId) && s.Time >= from && s.Time <= to)
                .ToListAsync(cancellationToken))
            .ToLookup(s => s.RecordingId);
        var calibrated = recordings.Select(recording => (recording, DeviceCalibration.Calibrate(intervals,
                records[recording.Id].Select(s => new DeviceRecord(Utc(s.Time), s.DistanceMetres, s.Speed, s.HeartRate, s.Power, s.Cadence)).ToList(),
                sets, lap)))
            .ToList();
        return (sets, calibrated);
    }

    private static async Task<DeviceRecording?> ExistingAsync(StatisticsDbContext storage, Guid rider, string hash, CancellationToken cancellationToken) =>
        await storage.Set<DeviceRecording>().AsNoTracking().SingleOrDefaultAsync(r => r.UserId == rider && r.ContentHash == hash, cancellationToken);

    /// <summary>The recording with <see cref="DeviceRecordingDTO.SpeedAvailable"/> against <paramref name="session"/>.</summary>
    private static async Task<DeviceRecordingDTO> DtoAsync(StatisticsDbContext storage, DeviceRecording recording, RidingSession session,
        CancellationToken cancellationToken)
    {
        var (_, calibrated) = await CalibrateAsync(storage, session, [recording], cancellationToken);
        return Dto(recording, calibrated[0].Result.SpeedAvailable);
    }

    private static DeviceRecordingDTO Dto(DeviceRecording recording, bool speedAvailable) => new(
        recording.Id, recording.Source, recording.DeviceName, RiderSessionEndpoints.Utc(recording.TimeStart),
        RiderSessionEndpoints.Utc(recording.TimeEnd), RiderSessionEndpoints.Utc(recording.UploadedAt), speedAvailable);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static ProblemHttpResult Problem(int status, string code, string title, string detail) => TypedResults.Problem(
        statusCode: status, title: title, detail: detail, extensions: new Dictionary<string, object?> { ["code"] = code });
}
