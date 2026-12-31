using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Messaging;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's own device recordings (FIT files from a head unit or watch) lined up with VeloTime's passings
/// (api/device-recording-contract.md). A recording belongs to the rider and is found by its stored records inside the session
/// being read; calibration and pinning run on every read against the session's current samples, so a recompute never
/// leaves a recording stale. The rider uploads and deletes; the rider or a coach with <c>rider.view</c> reads. Device
/// data is kept out of the MCP server: no route here accepts personal access tokens. An upload that stores records in a
/// session, a re-upload adding records to one and a delete enqueue <c>RidingSessionChangedV1</c> (Updated) in the same
/// transaction for each affected closed session of the rider, so Export can tell a sent file is out of date, and
/// work out the power bests of the sessions again (<see cref="SessionPowerBests"/>).
/// </summary>
internal static class DeviceRecordingEndpoints
{
    /// <summary>The largest file accepted (10 MB), uploaded or decompressed from a ZIP.</summary>
    internal const long MaxFileBytes = DeviceUploadReader.MaxFileBytes;
    /// <summary>The largest upload request: the file and its multipart framing. Over it the request gets the coded 413 too
    /// (<see cref="UseDeviceUploadLimit"/>).</summary>
    internal const long MaxRequestBytes = MaxFileBytes + 64 * 1024;
    /// <summary>The most recordings with records inside one session: each is calibrated on every read of the session.</summary>
    internal const int MaxRecordingsPerSession = 10;
    /// <summary>Tries at adding records to a recording that other requests are changing too.</summary>
    private const int MaxSaveAttempts = 5;
    /// <summary>Records this close to one of the rider's sessions are stored; the rest of the file is discarded.</summary>
    internal static readonly TimeSpan SessionMargin = TimeSpan.FromMinutes(10);
    /// <summary>Device records read around a session on top of its window, for the clock offset search.</summary>
    private static readonly TimeSpan OffsetMargin = TimeSpan.FromSeconds(DeviceCalibration.SearchSeconds + DeviceCalibration.MaxDeviceGapSeconds);

    internal static void MapDeviceRecordingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapPost("/sessions/{id:guid}/device-recordings", Upload).WithName("UploadOwnDeviceRecording")
            .WithSummary("Upload a FIT file (or a ZIP holding exactly one) from the signed-in rider's device for one of their sessions (multipart part 'file', at most 10 MB); the part overlapping their sessions (±10 minutes) is stored, the same file again returns the existing recording with any records it now has near a session added")
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes), new DeviceUploadLimitMetadata())
            .WithFormOptions(multipartBodyLengthLimit: MaxRequestBytes)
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

    /// <summary>Marks the upload route for <see cref="UseDeviceUploadLimit"/>.</summary>
    private sealed class DeviceUploadLimitMetadata;

    /// <summary>
    /// Reads the upload route's form before the endpoint binds it, so a body over the route's limits gets problem
    /// <c>device-recording.too-large</c> (413) and a malformed form <c>device-recording.unreadable</c> (400) instead of
    /// the framework's bare status. The endpoint binds the form read here. Runs after authorization: an anonymous body is
    /// never read.
    /// </summary>
    internal static IApplicationBuilder UseDeviceUploadLimit(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (context.GetEndpoint()?.Metadata.GetMetadata<DeviceUploadLimitMetadata>() is null || !request.HasFormContentType)
        {
            await next(context);
            return;
        }
        if (request.ContentLength > MaxRequestBytes)
        {
            await WriteAsync(TooLarge());
            return;
        }
        try
        {
            await request.ReadFormAsync(context.RequestAborted);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            await WriteAsync(TooLarge());
            return;
        }
        catch (InvalidDataException exception)
        {
            // The form reader's limits (multipart body length, value count) throw this as well as malformed input.
            await WriteAsync(exception.Message.Contains("limit", StringComparison.OrdinalIgnoreCase) ? TooLarge() : UnreadableForm());
            return;
        }
        catch (IOException exception) when (exception is not BadHttpRequestException && !context.RequestAborted.IsCancellationRequested)
        {
            // A body that ends inside a part ("Unexpected end of Stream"). Other BadHttpRequestExceptions keep the
            // framework's status; an aborted request has no one to answer.
            await WriteAsync(UnreadableForm());
            return;
        }
        await next(context);

        async Task WriteAsync(ProblemHttpResult problem)
        {
            context.Response.Headers.CacheControl = "no-store";
            await problem.ExecuteAsync(context);
        }

        static ProblemHttpResult UnreadableForm() => Problem(StatusCodes.Status400BadRequest, DeviceRecordingProblems.Unreadable,
            "Unreadable device file", "Send the device's FIT file as the multipart part 'file'.");
    });

    private static async Task<Results<Created<DeviceRecordingDTO>, Ok<DeviceRecordingDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Upload(
        Guid id, IFormFile? file, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, TimeProvider clock,
        [FromServices] IStatisticsEventPublisher events, CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (file is null || file.Length == 0)
            return Problem(StatusCodes.Status400BadRequest, DeviceRecordingProblems.Unreadable, "Unreadable device file",
                "Send the device's FIT file as the multipart part 'file'.");
        if (file.Length > MaxFileBytes) return TooLarge();

        byte[] content;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream((int)file.Length))
        {
            await stream.CopyToAsync(buffer, cancellationToken);
            content = buffer.ToArray();
        }
        var upload = await DeviceUploadReader.ReadAsync(content, cancellationToken);
        if (upload.Status == DeviceUploadStatus.TooLarge) return TooLarge();
        if (upload is not { Status: DeviceUploadStatus.Read, File: { } device, ContentHash: { } hash })
            return Problem(StatusCodes.Status400BadRequest, DeviceRecordingProblems.Unreadable, "Unreadable device file",
                "The file is not a FIT activity with record messages, nor a ZIP holding exactly one.");
        // At least one record inside this session: first and last alone say nothing about a gap over it.
        if (!device.Records.Any(r => r.Time >= session.TimeStart && r.Time <= session.TimeEnd))
            return Problem(StatusCodes.Status422UnprocessableEntity, DeviceRecordingProblems.NoOverlap, "Device file does not overlap the session",
                "The file has no records during the session.");

        // Store only the records near any of the rider's sessions (not only this one): one file can cover several.
        var (from, to) = (device.Records[0].Time - SessionMargin, device.Records[^1].Time + SessionMargin);
        var windows = (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All)
                .Where(s => s.TimeStart <= to && s.TimeEnd >= from)
                .Select(s => new { s.TimeStart, s.TimeEnd })
                .ToListAsync(cancellationToken))
            .Select(w => (Start: w.TimeStart, End: w.TimeEnd))
            .ToList();
        var kept = device.Records
            .Where(r => windows.Any(w => r.Time >= w.Start - SessionMargin && r.Time <= w.End + SessionMargin))
            .ToList();
        if (kept.Count == 0) // the session is one of the windows and has records, so this does not happen
            return Problem(StatusCodes.Status422UnprocessableEntity, DeviceRecordingProblems.NoOverlap, "Device file does not overlap the session",
                "The file has no records during the session.");

        if (await storage.Set<DeviceRecording>().AnyAsync(r => r.UserId == rider && r.ContentHash == hash, cancellationToken))
            return await AddMissingAsync(storage, events, clock, rider, hash, kept, windows, session, cancellationToken);

        if (await TooManyAsync(storage, rider, null, kept, windows, cancellationToken))
            return TooMany();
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
        recording.Data = DeviceRecordingData.From(recording.Id, kept);
        await using (var transaction = await storage.Database.BeginTransactionAsync(cancellationToken))
        {
            storage.Add(recording);
            try
            {
                await storage.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                // The same file uploaded concurrently: the other request stored it (and announced its sessions).
                await transaction.RollbackAsync(cancellationToken);
                return await AddMissingAsync(storage, events, clock, rider, hash, kept, windows, session, cancellationToken);
            }
            await EnqueueChangedAsync(storage, events, rider, kept, recording.UploadedAt, cancellationToken);
            storage.ChangeTracker.Clear();
            await SessionPowerBests.RefreshAsync(storage, rider, [new(rider, recording.TimeStart, recording.TimeEnd)],
                clock.GetUtcNow().UtcDateTime, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        storage.ChangeTracker.Clear();
        return TypedResults.Created($"/api/statistics/me/sessions/{session.Id}/device-data",
            await DtoAsync(storage, recording, session, cancellationToken));
    }

    /// <summary>
    /// The same file again: adds the records now near one of the rider's sessions that are not stored yet (a session that
    /// was not there at the first upload, after late passings or a recompute) and widens the recording; 200 either way.
    /// Stored records without a temperature take the file's: recordings from before temperatures were kept have none. That
    /// alone announces nothing, as the conditions never put an export out of date (api/export-contract.md "Conditions").
    /// When another request changed the recording meanwhile, what is missing is worked out again from what it stored.
    /// </summary>
    private static async Task<Results<Created<DeviceRecordingDTO>, Ok<DeviceRecordingDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> AddMissingAsync(
        StatisticsDbContext storage, IStatisticsEventPublisher events, TimeProvider clock, Guid rider, string hash,
        List<DeviceRecord> kept, List<(DateTime Start, DateTime End)> windows, RidingSession session, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            storage.ChangeTracker.Clear();
            var recording = await storage.Set<DeviceRecording>().Include(r => r.Data)
                                .SingleOrDefaultAsync(r => r.UserId == rider && r.ContentHash == hash, cancellationToken)
                            ?? throw new InvalidOperationException("The device recording was deleted during the upload.");
            var stored = recording.Data?.Records() ?? [];
            var times = stored.Select(r => r.Time).ToHashSet();
            var missing = kept.Where(r => !times.Contains(r.Time)).ToList();
            var measured = kept.Where(r => r.Temperature is not null).ToDictionary(r => r.Time, r => r.Temperature);
            var warmed = stored.Any(r => r.Temperature is null && measured.ContainsKey(r.Time));
            if (missing.Count == 0 && !warmed) return TypedResults.Ok(await DtoAsync(storage, recording, session, cancellationToken));
            if (await TooManyAsync(storage, rider, recording.Id, missing, windows, cancellationToken))
                return TooMany();

            var records = stored
                .Select(r => r.Temperature is null && measured.TryGetValue(r.Time, out var kelvin) ? r with { Temperature = kelvin } : r)
                .Concat(missing).OrderBy(r => r.Time).ToList();
            if (recording.Data is { } data) data.Set(records);
            else recording.Data = DeviceRecordingData.From(recording.Id, records);
            recording.TimeStart = records[0].Time;
            recording.TimeEnd = records[^1].Time;
            await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await storage.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (attempt < MaxSaveAttempts
                && (exception is DbUpdateConcurrencyException || IsUniqueViolation(exception)))
            {
                await transaction.RollbackAsync(cancellationToken);
                continue;
            }
            await EnqueueChangedAsync(storage, events, rider, missing, clock.GetUtcNow().UtcDateTime, cancellationToken);
            storage.ChangeTracker.Clear();
            await SessionPowerBests.RefreshAsync(storage, rider, [new(rider, recording.TimeStart, recording.TimeEnd)],
                clock.GetUtcNow().UtcDateTime, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return TypedResults.Ok(await DtoAsync(storage, recording, session, cancellationToken));
        }
    }

    /// <summary>
    /// Whether adding <paramref name="records"/> would make one more than <see cref="MaxRecordingsPerSession"/> recordings
    /// counted on one of the rider's sessions in <paramref name="windows"/>. As on read (<see cref="OverlappingAsync"/>), a
    /// recording counts on a session only with stored records inside the session, not for spanning it.
    /// </summary>
    private static async Task<bool> TooManyAsync(StatisticsDbContext storage, Guid rider, Guid? self, List<DeviceRecord> records,
        List<(DateTime Start, DateTime End)> windows, CancellationToken cancellationToken)
    {
        var added = windows.Where(w => records.Any(r => r.Time >= w.Start && r.Time <= w.End)).ToList();
        if (added.Count == 0) return false;
        var (first, last) = (added.Min(w => w.Start), added.Max(w => w.End));
        var others = (await storage.Set<DeviceRecording>().AsNoTracking()
                .Where(r => r.UserId == rider && r.Id != self && r.TimeStart <= last && r.TimeEnd >= first && r.Data != null)
                .Select(r => new { r.Data!.TimeStart, r.Data.TimeDeltas })
                .ToListAsync(cancellationToken))
            .Select(d => DeviceRecordingData.Times(d.TimeStart, d.TimeDeltas))
            .ToList();
        return added.Any(w => others.Count(times => AnyInside(times, w.Start, w.End)) >= MaxRecordingsPerSession);
    }

    /// <summary>A unique or primary key violation (PostgreSQL 23505; SQLite constraint codes 2067 and 1555 in the test
    /// host): a concurrent upload of the same file stored the rows first. Any other failure is not swallowed.</summary>
    private static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException switch
    {
        Npgsql.PostgresException postgres => postgres.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation,
        { } inner when inner.GetType().FullName == "Microsoft.Data.Sqlite.SqliteException" =>
            inner.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(inner) is 2067 or 1555,
        _ => false,
    };

    /// <summary>Whether any of the ascending <paramref name="times"/> is from <paramref name="start"/> to <paramref name="end"/>.</summary>
    private static bool AnyInside(DateTime[] times, DateTime start, DateTime end)
    {
        var at = Array.BinarySearch(times, start);
        if (at < 0) at = ~at;
        return at < times.Length && times[at] <= end;
    }

    /// <summary>
    /// Enqueues <c>RidingSessionChangedV1</c> (Updated) for the rider's closed sessions with any of <paramref name="records"/>
    /// inside them (a recording is on a session through its records inside it). In the caller's transaction.
    /// </summary>
    private static async Task EnqueueChangedAsync(StatisticsDbContext storage, IStatisticsEventPublisher events, Guid rider,
        List<DeviceRecord> records, DateTime now, CancellationToken cancellationToken)
    {
        var affected = await SessionsWithAsync(storage, rider, records.Select(r => r.Time).Order().ToArray(), cancellationToken);
        await events.EnqueueAsync(RidingSessionChanges.DeviceDataChanged(affected, now), cancellationToken);
    }

    /// <summary>The rider's sessions with any of the ascending <paramref name="times"/> inside them.</summary>
    private static async Task<List<RidingSession>> SessionsWithAsync(StatisticsDbContext storage, Guid rider, DateTime[] times,
        CancellationToken cancellationToken)
    {
        if (times.Length == 0) return [];
        var (first, last) = (times[0], times[^1]);
        var sessions = await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All)
            .Where(s => s.TimeStart <= last && s.TimeEnd >= first)
            .ToListAsync(cancellationToken);
        return sessions.Where(s => AnyInside(times, s.TimeStart, s.TimeEnd)).ToList();
    }

    private static ProblemHttpResult TooLarge() => Problem(StatusCodes.Status413PayloadTooLarge, DeviceRecordingProblems.TooLarge,
        "Device file too large", $"The FIT file may be at most {MaxFileBytes / (1024 * 1024)} MB.");

    private static ProblemHttpResult TooMany() => Problem(StatusCodes.Status422UnprocessableEntity, DeviceRecordingProblems.TooMany,
        "Too many device recordings", $"A session can have at most {MaxRecordingsPerSession} device recordings; delete one first.");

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
        Guid recordingId, ClaimsPrincipal user, StatisticsDbContext storage, TimeProvider clock,
        [FromServices] IStatisticsEventPublisher events, CancellationToken cancellationToken)
    {
        if (RiderSessionEndpoints.Rider(user) is not { } rider) return TypedResults.Forbid();
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        // Changes nothing but locks the recording: a re-upload widening it commits first, and the range read next has its records.
        var own = storage.Set<DeviceRecording>().Where(r => r.Id == recordingId && r.UserId == rider);
        if (await own.ExecuteUpdateAsync(r => r.SetProperty(x => x.TimeEnd, x => x.TimeEnd), cancellationToken) == 0)
            return TypedResults.NotFound();
        var recording = await own.AsNoTracking().Include(r => r.Data).SingleAsync(cancellationToken);
        // The sessions the recording was on: those with any of its records inside them, found before the records go.
        var affected = await SessionsWithAsync(storage, rider, recording.Data?.Times() ?? [], cancellationToken);
        await events.EnqueueAsync(RidingSessionChanges.DeviceDataChanged(affected, clock.GetUtcNow().UtcDateTime), cancellationToken);
        // The foreign key cascades too; deleting the data first does not rely on it.
        await storage.Set<DeviceRecordingData>().Where(d => d.RecordingId == recordingId).ExecuteDeleteAsync(cancellationToken);
        await storage.Set<DeviceRecording>().Where(r => r.Id == recordingId && r.UserId == rider).ExecuteDeleteAsync(cancellationToken);
        await SessionPowerBests.RefreshAsync(storage, rider, [new(rider, recording.TimeStart, recording.TimeEnd)],
            clock.GetUtcNow().UtcDateTime, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>The session's device data (api/device-recording-contract.md "Read for a session"), also read by Export.</summary>
    internal static async Task<Results<Ok<SessionDeviceDataDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> DataOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();

        var recordings = await OverlappingAsync(storage, rider, session, cancellationToken);
        if (recordings.Count == 0) return TypedResults.Ok(new SessionDeviceDataDTO([], [], [], []));
        var (sets, calibrated, power, _, _) = await CalibrateAsync(storage, session, recordings, cancellationToken);

        // Where recordings overlap each other, the latest upload wins for its seconds (on the session's clock).
        var bySecond = new SortedDictionary<long, PinnedSample>();
        foreach (var (_, result) in calibrated)
            foreach (var sample in result.Samples)
                bySecond[sample.Time.Ticks / TimeSpan.TicksPerSecond] = sample;
        var samples = bySecond.Values
            .Select(s => new DeviceSampleDTO(RiderSessionEndpoints.Utc(s.Time), s.DistanceMetres, s.Speed, s.HeartRate, s.Power, s.Cadence, s.Temperature))
            .ToList();
        var setDtos = sets.Select((set, index) => new DeviceSetDTO(RiderSessionEndpoints.Utc(set.Start), RiderSessionEndpoints.Utc(set.End),
                calibrated.Select(c => c.Result.ExtraDistanceRatios[index]).LastOrDefault(r => r is not null),
                calibrated.Select(c => c.Result.DevelopmentMetres[index]).LastOrDefault(d => d is not null)))
            .ToList();
        return TypedResults.Ok(new SessionDeviceDataDTO(
            calibrated.Select(c => Dto(c.Recording, c.Result.SpeedAvailable)).ToList(), samples, setDtos, RiderPowerBestEndpoints.Dtos(power)));
    }

    /// <summary>The rider's latest <see cref="MaxRecordingsPerSession"/> recordings with stored records inside the session (the upload keeps
    /// to the cap; concurrent uploads could pass it) and their <see cref="DeviceRecording.Data"/>, oldest upload first.</summary>
    internal static async Task<List<DeviceRecording>> OverlappingAsync(StatisticsDbContext storage, Guid rider, RidingSession session,
        CancellationToken cancellationToken)
    {
        var overlapping = await storage.Set<DeviceRecording>().AsNoTracking().Include(r => r.Data)
            .Where(r => r.UserId == rider && r.TimeStart <= session.TimeEnd && r.TimeEnd >= session.TimeStart)
            .OrderBy(r => r.UploadedAt).ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
        // Spanning the session is not enough: a file covering the sessions before and after it, stopped during it,
        // is stored as one recording with no records here.
        return overlapping.Where(r => r.Data is { } data && AnyInside(data.Times(), session.TimeStart, session.TimeEnd))
            .TakeLast(MaxRecordingsPerSession).ToList();
    }

    /// <summary>
    /// Calibrates each recording against the session's current samples: the sets as <c>/sets</c> splits them, and the lap as
    /// the session's most common closed-loop length. The power inside the session is gathered from the same records, on the
    /// devices' own clock as <see cref="RiderPowerBestEndpoints"/> reads it, so both show the same bests. The recordings
    /// have their <see cref="DeviceRecording.Data"/> loaded.
    /// </summary>
    internal static async Task<CalibratedSession> CalibrateAsync(
        StatisticsDbContext storage, RidingSession session, IReadOnlyList<DeviceRecording> recordings, CancellationToken cancellationToken)
    {
        var rows = await storage.OwnSamples(session)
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
        var records = recordings.ToDictionary(r => r.Id,
            r => (r.Data?.Records() ?? []).Where(s => s.Time >= from && s.Time <= to).ToList());
        var calibrated = recordings.Select(recording => (recording, DeviceCalibration.Calibrate(intervals, records[recording.Id], sets, lap)))
            .ToList();
        var power = new PowerBests();
        for (var order = 0; order < recordings.Count; order++)
            foreach (var sample in records[recordings[order].Id])
                if (sample.Power is { } watts && sample.Time >= session.TimeStart && sample.Time <= session.TimeEnd)
                    power.Add(sample.Time, watts, order);
        return new(sets, calibrated, power, records, lap);
    }

    /// <summary>A session's recordings (oldest upload first) calibrated against it, with their stored records and the length of its lap.</summary>
    internal sealed record CalibratedSession(List<SessionSet> Sets, List<(DeviceRecording Recording, DeviceCalibrationResult Result)> Recordings,
        PowerBests Power, IReadOnlyDictionary<Guid, List<DeviceRecord>> Records, double? LapMetres);

    /// <summary>The recording with <see cref="DeviceRecordingDTO.SpeedAvailable"/> against <paramref name="session"/>.</summary>
    private static async Task<DeviceRecordingDTO> DtoAsync(StatisticsDbContext storage, DeviceRecording recording, RidingSession session,
        CancellationToken cancellationToken)
    {
        var calibrated = await CalibrateAsync(storage, session, [recording], cancellationToken);
        return Dto(recording, calibrated.Recordings[0].Result.SpeedAvailable);
    }

    private static DeviceRecordingDTO Dto(DeviceRecording recording, bool speedAvailable) => new(
        recording.Id, recording.Source, recording.DeviceName, RiderSessionEndpoints.Utc(recording.TimeStart),
        RiderSessionEndpoints.Utc(recording.TimeEnd), RiderSessionEndpoints.Utc(recording.UploadedAt), speedAvailable);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static ProblemHttpResult Problem(int status, string code, string title, string detail) => TypedResults.Problem(
        statusCode: status, title: title, detail: detail, extensions: new Dictionary<string, object?> { ["code"] = code });
}
