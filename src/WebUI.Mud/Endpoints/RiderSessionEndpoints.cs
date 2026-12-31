using VeloTime.Module.Export;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using FromServices = Microsoft.AspNetCore.Mvc.FromServicesAttribute;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// BFF routes for riding sessions. <c>/me</c> is the signed-in rider's own; <c>/riders/{riderId}</c> mirrors its reads
/// for coaches (api/access-contract.md "Coach access (phase 3)"). The Statistics API scopes every call to the token's
/// user and answers 403 for a rider the caller may not read; the shared BFF filter forwards 403 and 404.
/// </summary>
internal static class RiderSessionEndpoints
{
    internal static void MapRiderSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization();
        MapReads(me);
        MapRacePace(me);
        MapTeamEfforts(endpoints.MapGroup("/teams/{teamId:guid}/efforts").RequireAuthorization());
        MapTeamTargets(endpoints.MapGroup("/teams/{teamId:guid}/targets").RequireAuthorization());
        endpoints.MapGet("/teams/{teamId:guid}/live", (Guid teamId, HttpContext http, [FromServices] IRiderLiveService live, CancellationToken cancellationToken,
            int metres = 4000, DateTimeOffset? start = null) => RelayAsync(http, live.OpenTeamAsync(teamId, metres, start, cancellationToken), cancellationToken))
            .RequireAuthorization();
        // The live stream (docs/live-rider-feed-plan.md phase 2): relays the Statistics API's events to the browser.
        // The coaching page (docs/rider-overview-plan.md "Coaching area"): every coached rider with this week's distance.
        me.MapGet("/coaching", async (HttpContext http, [FromServices] IRiderOverviewService overview, CancellationToken cancellationToken,
            string timeZone = "UTC") =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await overview.GetCoachedRidersAsync(timeZone, cancellationToken));
        });
        me.MapGet("/live", (HttpContext http, [FromServices] IRiderLiveService live, CancellationToken cancellationToken) =>
            RelayAsync(http, live.OpenAsync(null, cancellationToken), cancellationToken));
        // Ranking details (docs/ranking-groups-plan.md): the rider's own date of birth and gender category.
        me.MapGet("/ranking-profile", async (HttpContext http, [FromServices] IRankingProfileService ranking, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await ranking.GetAsync(cancellationToken));
        });
        me.MapPut("/ranking-profile", async (RankingProfileDTO request, [FromServices] IRankingProfileService ranking, CancellationToken cancellationToken) =>
        {
            if (!RankingGroups.IsBirthDate(request.BirthDate, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1)) ||
                request.Gender is not null && !RankingGroups.IsGender(request.Gender))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["profile"] = ["Enter a valid date of birth and gender category, or leave them empty."] });
            return Results.Ok(await ranking.SaveAsync(request, cancellationToken));
        });
        // The rider's own public/private switch for public statistics.
        me.MapGet("/profile-visibility", async (HttpContext http, [FromServices] IRankingProfileService ranking, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await ranking.GetVisibilityAsync(cancellationToken));
        });
        me.MapPut("/profile-visibility", async (ProfileVisibilityDTO request, [FromServices] IRankingProfileService ranking, CancellationToken cancellationToken) =>
            Results.Ok(await ranking.SaveVisibilityAsync(request, cancellationToken)));
        // The rider's own statistics display name, checked here too so a bad name never reaches the Statistics API.
        me.MapGet("/profile-name", async (HttpContext http, [FromServices] IRankingProfileService ranking, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await ranking.GetNameAsync(cancellationToken));
        });
        me.MapPut("/profile-name", async (ProfileNameDTO request, [FromServices] IRankingProfileService ranking, CancellationToken cancellationToken) =>
        {
            if (!ProfileNames.IsValid(request?.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"Enter a name of {ProfileNames.MinLength} to {ProfileNames.MaxLength} characters."] });
            return Results.Ok(await ranking.SaveNameAsync(request! with { Name = ProfileNames.Normalize(request.Name) }, cancellationToken));
        });
        // Device recordings (api/device-recording-contract.md): only the rider uploads and deletes; coaches read below.
        me.MapPost("/sessions/{id:guid}/device-recordings", UploadDeviceRecordingAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(DeviceRecordingRoutes.MaxFileBytes + DeviceRecordingRoutes.MultipartOverhead))
            .WithFormOptions(multipartBodyLengthLimit: DeviceRecordingRoutes.MaxFileBytes + DeviceRecordingRoutes.MultipartOverhead);
        me.MapDelete("/device-recordings/{recordingId:guid}", async (Guid recordingId, [FromServices] IDeviceRecordingService recordings,
            CancellationToken cancellationToken) =>
            await recordings.DeleteAsync(recordingId, cancellationToken) ? Results.NoContent() : Results.NotFound());
        me.MapPut("/sessions/{id:guid}/total-mass", async (Guid id, SaveTotalMassRequest request, [FromServices] IDeviceRecordingService recordings,
            CancellationToken cancellationToken) =>
        {
            if (!SaveTotalMassRequest.IsValid(request.TotalMass))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["totalMass"] = [$"Enter {SaveTotalMassRequest.Min} to {SaveTotalMassRequest.Max} kg, or leave it empty."] });
            await recordings.SaveTotalMassAsync(id, request.TotalMass, cancellationToken);
            return Results.NoContent();
        });
        me.MapPut("/session-items", async (RiderSessionItemsDTO request, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
            Results.Ok(new RiderSessionItemsDTO(await sessions.SaveSelectedItemsAsync(request.StatisticsItemIds ?? [], cancellationToken))));

        // Read only: there is no PUT for another rider's selection (decision 5).
        var riders = endpoints.MapGroup("/riders/{riderId:guid}").RequireAuthorization();
        MapReads(riders);
        MapRacePace(riders);
        riders.MapGet("/profile", async (Guid riderId, HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await sessions.GetRiderProfileAsync(riderId, cancellationToken) is { } profile ? Results.Ok(profile) : Results.NotFound();
        });
        // Coach live (docs/live-rider-feed-plan.md phase 3): one coached rider, or a squad of them in one stream.
        riders.MapGet("/live", (Guid riderId, HttpContext http, [FromServices] IRiderLiveService live, CancellationToken cancellationToken) =>
            RelayAsync(http, live.OpenAsync(riderId, cancellationToken), cancellationToken));
        endpoints.MapGet("/coach/live", (HttpContext http, [FromServices] IRiderLiveService live, CancellationToken cancellationToken,
            string? riders = null) =>
        {
            var ids = (riders ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty).Distinct().ToList();
            if (ids.Count is 0 or > RiderLiveRoutes.MaxSquadRiders || ids.Contains(Guid.Empty))
                return Task.FromResult(Results.Problem(statusCode: 400,
                    detail: $"Pass riders as 1-{RiderLiveRoutes.MaxSquadRiders} comma-separated rider ids."));
            return RelayAsync(http, live.OpenSquadAsync(ids, cancellationToken), cancellationToken);
        }).RequireAuthorization();
    }

    /// <summary>Streams the multipart <c>file</c> part to Statistics: 201 for a new recording, 200 for a file uploaded before.
    /// Refusals keep the Statistics problem code (the shared BFF filter maps <see cref="DeviceRecordingFailure"/>).</summary>
    private static async Task<IResult> UploadDeviceRecordingAsync(Guid id, HttpRequest request, [FromServices] IDeviceRecordingService recordings,
        CancellationToken cancellationToken)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        if (request.ContentLength > DeviceRecordingRoutes.MaxFileBytes + DeviceRecordingRoutes.MultipartOverhead)
            return TooLarge();
        if (!request.HasFormContentType) return Unreadable();
        IFormCollection form;
        try { form = await request.ReadFormAsync(cancellationToken); }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge) { return TooLarge(); }
        // The form reader's limits (multipart body length, value count) throw this as well as malformed input.
        catch (InvalidDataException exception) { return exception.Message.Contains("limit", StringComparison.OrdinalIgnoreCase) ? TooLarge() : Unreadable(); }
        // A body that ends inside a part ("Unexpected end of Stream"); other BadHttpRequestExceptions keep the framework's status.
        catch (IOException exception) when (exception is not BadHttpRequestException && !cancellationToken.IsCancellationRequested) { return Unreadable(); }
        if (form.Files.GetFile(DeviceRecordingRoutes.FilePart) is not { Length: > 0 } file) return Unreadable();
        if (file.Length > DeviceRecordingRoutes.MaxFileBytes) return TooLarge();
        await using var stream = file.OpenReadStream();
        var upload = await recordings.UploadAsync(id, stream, Path.GetFileName(file.FileName), file.ContentType, cancellationToken);
        return upload.AlreadyUploaded ? Results.Ok(upload.Recording) : Results.Json(upload.Recording, statusCode: StatusCodes.Status201Created);

        static IResult TooLarge() => Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge,
            detail: $"The file may be at most {DeviceRecordingRoutes.MaxFileBytes / (1024 * 1024)} MB.",
            extensions: new Dictionary<string, object?> { ["code"] = DeviceRecordingProblems.TooLarge });
        static IResult Unreadable() => Results.Problem(statusCode: StatusCodes.Status400BadRequest,
            detail: "Send the device's FIT file, or a ZIP holding it, as the multipart part 'file'.",
            extensions: new Dictionary<string, object?> { ["code"] = DeviceRecordingProblems.Unreadable });
    }

    /// <summary>Relays a Statistics API stream to the browser, or its refusal status (403, 429).</summary>
    private static async Task<IResult> RelayAsync(HttpContext http, Task<IAsyncEnumerable<RiderLiveMessage>> open,
        CancellationToken cancellationToken)
    {
        IAsyncEnumerable<RiderLiveMessage> messages;
        try { messages = await open; }
        catch (HttpRequestException exception) when (exception.StatusCode is { } status)
        {
            return Results.StatusCode((int)status);
        }
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        return TypedResults.ServerSentEvents(Relay(messages, cancellationToken));
    }

    private static async IAsyncEnumerable<System.Net.ServerSentEvents.SseItem<string>> Relay(IAsyncEnumerable<RiderLiveMessage> messages,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var message in messages.WithCancellation(cancellationToken))
            yield return new(message.Data, message.EventType);
    }

    /// <summary>The rider in the route, or null on the <c>/me</c> group.</summary>
    private static Guid? Rider(HttpContext http) =>
        http.GetRouteValue("riderId") is { } value && Guid.TryParse(value.ToString(), out var rider) ? rider : null;

    /// <summary>What a riding team rode together (api/team-efforts-contract.md); the Statistics API asks Access who is in it.</summary>
    private static void MapTeamEfforts(RouteGroupBuilder group)
    {
        group.MapGet("", async (Guid teamId, DateTimeOffset from, DateTimeOffset to, int? metres, HttpContext http, [FromServices] ITeamEffortsService efforts,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await efforts.ListAsync(teamId, from, to, metres, cancellationToken));
        });
        group.MapGet("/detail", async (Guid teamId, DateTimeOffset start, int? metres, HttpContext http, [FromServices] ITeamEffortsService efforts,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await efforts.GetAsync(teamId, start, metres, cancellationToken));
        });
        group.MapGet("/detail.csv", async (Guid teamId, DateTimeOffset start, int? metres, HttpContext http, [FromServices] ITeamEffortsService efforts,
            [FromServices] IRidingTeamsService teams, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var effort = await efforts.GetAsync(teamId, start, metres, cancellationToken);
            var team = await teams.GetAsync(teamId, cancellationToken);
            var name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"team-{effort.Start.UtcDateTime:yyyyMMdd-HHmm}-{effort.DistanceMetres:0}m.csv");
            return Results.File(System.Text.Encoding.UTF8.GetBytes(Services.TeamEffortCsv.Write(effort, team)), "text/csv; charset=utf-8", name);
        });
        group.MapPut("/note", async (Guid teamId, DateTimeOffset start, int? metres, TeamEffortNoteDTO note, [FromServices] ITeamEffortsService efforts,
            CancellationToken cancellationToken) => Results.Ok(await efforts.SaveNoteAsync(teamId, start, metres, note, cancellationToken)));
    }

    private static void MapTeamTargets(RouteGroupBuilder group)
    {
        group.MapGet("", async (Guid teamId, HttpContext http, [FromServices] ITeamEffortsService efforts, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await efforts.TargetsAsync(teamId, cancellationToken));
        });
        group.MapPut("/{metres:int}", async (Guid teamId, int metres, SaveTeamTargetRequest request, [FromServices] ITeamEffortsService efforts,
            CancellationToken cancellationToken) => Results.Ok(await efforts.SaveTargetAsync(teamId, metres, request, cancellationToken)));
        group.MapDelete("/{metres:int}", async (Guid teamId, int metres, [FromServices] ITeamEffortsService efforts, CancellationToken cancellationToken) =>
        {
            await efforts.DeleteTargetAsync(teamId, metres, cancellationToken);
            return Results.NoContent();
        });
    }

    /// <summary>Race pace and the race effort marks it starts from (api/race-pace-contract.md); the Statistics API checks the values.</summary>
    private static void MapRacePace(RouteGroupBuilder group)
    {
        group.MapGet("/items/{statisticsItemId:guid}/race-pace", async (Guid statisticsItemId, HttpContext http,
            [FromServices] VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService pace, CancellationToken cancellationToken,
            string? start = null, Guid? trackId = null, double? lapMetres = null, double? target = null, Guid[]? include = null, Guid[]? exclude = null,
            Guid? referenceFacilityId = null, string? referenceConditions = null, double? referenceAirDensity = null,
            double? referenceElevation = null, double? referencePressure = null, double? referenceSeaLevelPressure = null,
            double? referenceTemperature = null, double? referenceHumidity = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var air = new VeloTime.WebUI.Mud.Client.Conditions.RiderConditionsReference(referenceFacilityId,
                string.Equals(referenceConditions, "Current", StringComparison.OrdinalIgnoreCase), referenceAirDensity, referenceElevation,
                referencePressure, referenceSeaLevelPressure, referenceTemperature, referenceHumidity);
            try
            {
                return Results.Ok(await pace.GetAsync(Rider(http), new(statisticsItemId, start, trackId, lapMetres, target, include, exclude, air),
                    cancellationToken));
            }
            catch (HttpRequestException exception) when (exception.StatusCode is System.Net.HttpStatusCode.BadRequest)
            {
                return Results.Problem(statusCode: 400, detail: exception.Message);
            }
        });
        const string mark = "/items/{statisticsItemId:guid}/race-efforts/{entryId:guid}";
        group.MapGet("/items/{statisticsItemId:guid}/race-efforts", async (Guid statisticsItemId, HttpContext http,
            [FromServices] VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService pace, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await pace.GetRaceEffortsAsync(Rider(http), statisticsItemId, cancellationToken));
        });
        group.MapPut(mark, (Guid statisticsItemId, Guid entryId, HttpContext http,
            [FromServices] VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService pace, CancellationToken cancellationToken) =>
            SetAsync(http, pace, statisticsItemId, entryId, true, cancellationToken));
        group.MapDelete(mark, (Guid statisticsItemId, Guid entryId, HttpContext http,
            [FromServices] VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService pace, CancellationToken cancellationToken) =>
            SetAsync(http, pace, statisticsItemId, entryId, false, cancellationToken));

        static async Task<IResult> SetAsync(HttpContext http, VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService pace, Guid item, Guid entry,
            bool raced, CancellationToken cancellationToken)
        {
            await pace.SetRaceEffortAsync(Rider(http), item, entry, raced, cancellationToken);
            return Results.NoContent();
        }
    }

    private static void MapReads(RouteGroupBuilder group)
    {
        group.MapGet("/sessions", async (HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken,
            Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, int offset = 0, int pageSize = RiderSessionRoutes.PageSize) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (offset < 0 || pageSize is < 1 or > 100 || facilityId == Guid.Empty || (from.HasValue && to.HasValue && from >= to))
                return Results.Problem(statusCode: 400, detail: "Use a nonnegative offset, a page size of 1-100, a nonempty facility ID and from before to.");
            return Results.Ok(await sessions.ListAsync(Rider(http), facilityId, from, to, offset, pageSize, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}", async (Guid id, HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await sessions.GetAsync(Rider(http), id, cancellationToken) is { } session ? Results.Ok(session) : Results.NotFound();
        });
        group.MapGet("/sessions/{id:guid}/entries", async (Guid id, HttpContext http, [FromServices] IRiderSessionService sessions,
            CancellationToken cancellationToken, Guid? statisticsItemId = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetEntriesAsync(Rider(http), id, statisticsItemId, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}/entries.csv", async (Guid id, HttpContext http, [FromServices] IRiderSessionService sessions,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var rider = Rider(http);
            if (await sessions.GetAsync(rider, id, cancellationToken) is not { } session) return Results.NotFound();
            var entries = await sessions.GetEntriesAsync(rider, id, null, cancellationToken);
            var name = $"session-{session.Session.TimeStart.UtcDateTime:yyyyMMdd-HHmm}.csv";
            return Results.File(System.Text.Encoding.UTF8.GetBytes(Services.RiderSessionCsv.Write(session, entries)), "text/csv; charset=utf-8", name);
        });
        // lap: the course points that start a new lap (api/export-contract.md "Laps"); none for the layout's lap line.
        group.MapGet("/sessions/{id:guid}/activity.{format}", async (Guid id, string format, HttpContext http,
            [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = SessionLapPoints.QueryName)] Guid[]? lap = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (format is not ("fit" or "tcx")) return Results.NotFound();
            if (!SessionLapPoints.IsValid(lap)) return Results.Problem(statusCode: 400, detail: SessionLapPoints.Invalid);
            var rider = Rider(http);
            if (await sessions.GetAsync(rider, id, cancellationToken) is not { } session) return Results.NotFound();
            var samples = await sessions.GetSamplesAsync(rider, id, cancellationToken);
            var course = http.RequestServices.GetService<Services.IExportCourseSource>() is { } courses
                ? await courses.GetAsync(session.Session.FacilityId, cancellationToken)
                : null;
            // The merged activity when the session has device recordings (api/export-contract.md "Device data").
            var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("VeloTime.WebUI.Mud.Export");
            var device = await Services.ExportDeviceData.ReadAsync(http.RequestServices.GetService<IDeviceRecordingService>(), rider, id,
                log, cancellationToken);
            // Only FIT has a place for the temperature.
            var conditions = format == "fit"
                ? await Services.ExportConditions.ReadAsync(
                    http.RequestServices.GetService<VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService>(), rider, id, log, cancellationToken)
                : null;
            var activity = ExportActivityBuilder.Build(session.Session, samples, course, device, lap, conditions);
            var name = $"session-{session.Session.TimeStart.UtcDateTime:yyyyMMdd-HHmm}.{format}";
            return format == "fit"
                ? Results.File(FitActivityWriter.Write(activity), FitActivityWriter.ContentType, name)
                : Results.File(TcxActivityWriter.Write(activity), TcxActivityWriter.ContentType, name);
        });
        group.MapGet("/items/{statisticsItemId:guid}/session-bests", async (Guid statisticsItemId, HttpContext http,
            [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken, int limit = RiderSessionRoutes.TrendSessions,
            DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (limit is < 1 or > 100) return Results.Problem(statusCode: 400, detail: "Use a limit of 1-100.");
            if (from >= to) return Results.Problem(statusCode: 400, detail: "Use from before to.");
            return Results.Ok(await sessions.GetTrendAsync(Rider(http), statisticsItemId, limit, from, to, cancellationToken));
        });
        // Results against conditions (docs/atmospheric-conditions-plan.md, phase 3).
        group.MapGet("/sessions/{id:guid}/conditions", async (Guid id, HttpContext http,
            [FromServices] VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService conditions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await conditions.GetSessionAsync(Rider(http), id, cancellationToken) is { } found ? Results.Ok(found) : Results.NotFound();
        });
        group.MapGet("/items/{statisticsItemId:guid}/conditions", async (Guid statisticsItemId, HttpContext http,
            [FromServices] VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService conditions, CancellationToken cancellationToken,
            DateTimeOffset? from = null, DateTimeOffset? to = null, Guid? referenceFacilityId = null, string? referenceConditions = null,
            double? referenceAirDensity = null, double? referenceElevation = null, double? referencePressure = null,
            double? referenceSeaLevelPressure = null, double? referenceTemperature = null, double? referenceHumidity = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (from >= to) return Results.Problem(statusCode: 400, detail: "Use from before to.");
            if (referenceConditions is not null && !string.Equals(referenceConditions, "Current", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(referenceConditions, "Average", StringComparison.OrdinalIgnoreCase))
                return Results.Problem(statusCode: 400, detail: "Use referenceConditions Average or Current.");
            var reference = new VeloTime.WebUI.Mud.Client.Conditions.RiderConditionsReference(referenceFacilityId,
                string.Equals(referenceConditions, "Current", StringComparison.OrdinalIgnoreCase), referenceAirDensity, referenceElevation,
                referencePressure, referenceSeaLevelPressure, referenceTemperature, referenceHumidity);
            try
            {
                return Results.Ok(await conditions.GetAnalysisAsync(Rider(http), statisticsItemId, from, to, reference, cancellationToken));
            }
            catch (HttpRequestException exception) when (exception.StatusCode is System.Net.HttpStatusCode.BadRequest)
            {
                // A reference the analysis can't use (a facility without conditions, a meaningless combination).
                return Results.Problem(statusCode: 400, detail: exception.Message);
            }
        });
        group.MapGet("/items/{statisticsItemId:guid}/drop-off", async (Guid statisticsItemId, HttpContext http,
            [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken, int limit = RiderSessionRoutes.TrendSessions,
            double? maxSeconds = null, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (limit is < 1 or > 100) return Results.Problem(statusCode: 400, detail: "Use a limit of 1-100.");
            if (from >= to) return Results.Problem(statusCode: 400, detail: "Use from before to.");
            if (maxSeconds is { } seconds && (!double.IsFinite(seconds) || seconds <= 0 || seconds > 3600))
                return Results.Problem(statusCode: 400, detail: "Use a maxSeconds above 0 and at most 3600.");
            return Results.Ok(await sessions.GetDropOffTrendAsync(Rider(http), statisticsItemId, limit, maxSeconds, from, to, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}/samples", async (Guid id, HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken,
            DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (from is null != to is null) return Results.Problem(statusCode: 400, detail: "Use both from and to, or neither.");
            if (from > to) return Results.Problem(statusCode: 400, detail: "Use from at or before to.");
            return Results.Ok(from is { } start && to is { } end
                ? await sessions.GetSamplesAsync(Rider(http), id, start, end, cancellationToken)
                : await sessions.GetSamplesAsync(Rider(http), id, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}/entries/{entryId:guid}/parts", async (Guid id, Guid entryId, HttpContext http,
            [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetPartsAsync(Rider(http), id, entryId, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}/device-data", async (Guid id, HttpContext http, [FromServices] IDeviceRecordingService recordings,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await recordings.GetAsync(Rider(http), id, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}/steady-efforts", async (Guid id, HttpContext http, [FromServices] IDeviceRecordingService recordings,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await recordings.GetSteadyEffortsAsync(Rider(http), id, cancellationToken));
        });
        group.MapGet("/sessions/{id:guid}/sets", async (Guid id, HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetSetsAsync(Rider(http), id, cancellationToken));
        });
        group.MapGet("/power-bests", async (HttpContext http, [FromServices] IDeviceRecordingService recordings, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await recordings.GetPowerBestsAsync(Rider(http), cancellationToken));
        });
        group.MapGet("/personal-bests", async (HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetPersonalBestsAsync(Rider(http), cancellationToken));
        });
        group.MapGet("/items/{statisticsItemId:guid}/personal-bests", async (Guid statisticsItemId, HttpContext http,
            [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken, int limit = RiderSessionRoutes.TopResults) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (limit is < 1 or > RiderSessionRoutes.MaxTopResults)
                return Results.Problem(statusCode: 400, detail: $"Use a limit of 1-{RiderSessionRoutes.MaxTopResults}.");
            return Results.Ok(await sessions.GetTopResultsAsync(Rider(http), statisticsItemId, limit, cancellationToken));
        });
        // The My riding overview (docs/rider-overview-plan.md): every card in one read, each card failing on its own.
        group.MapGet("/overview", async (HttpContext http, [FromServices] IRiderOverviewService overview, CancellationToken cancellationToken,
            string timeZone = "UTC") =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await overview.GetAsync(Rider(http), timeZone, cancellationToken));
        });
        group.MapGet("/activity", async (HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken,
            DateTimeOffset from, DateTimeOffset? to = null, string bucket = RiderActivityBuckets.Week, string timeZone = "UTC") =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetActivityAsync(Rider(http), from, to, bucket, timeZone, cancellationToken));
        });
        group.MapGet("/session-items", async (HttpContext http, [FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new RiderSessionItemsDTO(await sessions.GetSelectedItemsAsync(Rider(http), cancellationToken)));
        });
    }
}
