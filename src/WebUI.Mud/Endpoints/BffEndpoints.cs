using VeloTime.WebUI.Mud.Caching;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Access.Interface;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using ProfileClientContracts = VeloTime.Module.Profiles.Client;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class BffEndpoints
{
    internal static void MapBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api")
            .RequireAuthorization(new AuthorizeAttribute
            {
                AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme
            });
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
                {
                    await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
                }

                return await next(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }
            catch (TimingAssociationConflictException exception)
            {
                return Results.Json(exception.Preview, statusCode: StatusCodes.Status409Conflict);
            }
            catch (CourseLayoutRevisionConflictException exception)
            {
                return Results.Json(exception.Preview, statusCode: StatusCodes.Status409Conflict);
            }
            catch (ExportFailure failure)
            {
                // Export problems keep their code so the page can explain them (docs/session-export-plan.md).
                var status = (int?)failure.StatusCode is 400 or 401 or 403 or 404 or 409 or 422 ? (int)failure.StatusCode! : StatusCodes.Status502BadGateway;
                return Results.Problem(detail: failure.Message, statusCode: status,
                    extensions: failure.Code is null ? null : new Dictionary<string, object?> { ["code"] = failure.Code });
            }
            catch (DeviceRecordingFailure failure)
            {
                // Refused device files keep their code so the session page can explain them (api/device-recording-contract.md).
                var status = (int?)failure.StatusCode is 400 or 401 or 403 or 404 or 413 or 422 ? (int)failure.StatusCode! : StatusCodes.Status502BadGateway;
                return Results.Problem(detail: failure.Message, statusCode: status,
                    extensions: failure.Code is null ? null : new Dictionary<string, object?> { ["code"] = failure.Code });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var status = exception switch
                {
                    Module.Facilities.Client.ApiException upstream => upstream.StatusCode,
                    Module.Timing.Client.ApiException upstream => upstream.StatusCode,
                    Module.Statistics.Client.ApiException upstream => upstream.StatusCode,
                    Module.Profiles.Client.ApiException upstream => upstream.StatusCode,
                    Keycloak.ApiException upstream => upstream.StatusCode,
                    HttpRequestException { StatusCode: { } statusCode } => (int)statusCode,
                    _ => StatusCodes.Status502BadGateway
                };
                http.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("VeloTime.WebUI.Bff").LogError("BFF request failed for {Path}: {ExceptionType}, status {Status}",
                        http.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty), exception.GetType().Name, status);
                if (exception is Module.Profiles.Client.ApiException { StatusCode: StatusCodes.Status400BadRequest } profileError &&
                    !string.IsNullOrWhiteSpace(profileError.Response))
                {
                    return Results.Content(profileError.Response, "application/problem+json", statusCode: StatusCodes.Status400BadRequest);
                }
                return Results.Problem(
                    detail: exception is HttpRequestException && status is 400 or 409 or 422 or 503 ? exception.Message : null,
                    statusCode: status is 400 or 401 or 403 or 404 or 409 or 422 or 503 ? status : 502);
            }
        });

        api.MapGet("/antiforgery", (HttpContext context, IAntiforgery antiforgery) =>
            TypedResults.Ok(antiforgery.GetAndStoreTokens(context).RequestToken)).AllowAnonymous();

        // The deployment's map backgrounds, for the WebAssembly renderer (its own configuration lacks them).
        api.MapGet("/maps/basemaps", (IConfiguration configuration) =>
            TypedResults.Ok(VeloTime.WebUI.Mud.Client.Maps.MapBasemaps.Load(configuration).ToArray())).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);

        api.MapGet("/facilities", async (IFacilityService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetFacilitiesAsync(cancellationToken)).ToArray())).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        // The facilities rider-facing pickers list: Website in effect, or all of them for platform admins.
        api.MapGet("/facilities/visible", async (IFacilityService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetVisibleFacilitiesAsync(cancellationToken)).ToArray())).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        // The public facility map: visible facilities with their pins and active layout outlines.
        api.MapGet("/facilities/map", async ([Microsoft.AspNetCore.Mvc.FromServices] VeloTime.WebUI.Mud.Client.Maps.IFacilityMapService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetFacilityMapAsync(cancellationToken)).ToArray())).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        // Current atmospheric conditions (api/conditions-contract.md): the Today section and the facility map cards.
        api.MapGet("/facilities/conditions", async ([Microsoft.AspNetCore.Mvc.FromQuery(Name = "ids")] Guid[]? ids,
            [Microsoft.AspNetCore.Mvc.FromServices] VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService service,
            CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetManyAsync(ids ?? [], cancellationToken)).ToArray())).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        api.MapGet("/facilities/{facilityId:guid}/conditions", async Task<IResult> (Guid facilityId,
            [Microsoft.AspNetCore.Mvc.FromServices] VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService service,
            CancellationToken cancellationToken) =>
            await service.GetAsync(facilityId, cancellationToken) is { } conditions
                ? TypedResults.Ok(conditions)
                : TypedResults.NotFound()).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        api.MapGet("/facilities/{facilityId:guid}/conditions/forecast", async Task<IResult> (Guid facilityId,
            [Microsoft.AspNetCore.Mvc.FromServices] VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService service,
            CancellationToken cancellationToken) =>
            await service.GetForecastAsync(facilityId, cancellationToken) is { } forecast
                ? TypedResults.Ok(forecast)
                : TypedResults.NotFound()).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        api.MapGet("/facilities/{facilityId:guid}/layouts", async (Guid facilityId,
            IFacilityService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetFacilityLayoutsAsync(facilityId, cancellationToken)).ToArray())).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        api.MapGet("/layouts/{layoutId:guid}", async (Guid layoutId,
            IFacilityService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetCourseLayoutDetailAsync(layoutId, cancellationToken))).AllowAnonymous()
            .CacheOutput(PublicOutputCache.Facilities);
        // Where laps of an exported session can start (api/export-contract.md "Laps").
        api.MapGet("/facilities/{facilityId:guid}/lap-points", async (Guid facilityId, DateTimeOffset at,
            IFacilityService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetLapPointsAsync(facilityId, at, cancellationToken))).RequireAuthorization();
        api.MapGet("/facilities/{facilityId:guid}/installations", async (Guid facilityId,
            IFacilityService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetInstallationsAsync(facilityId, cancellationToken)).ToArray()));

        api.MapGet("/timing/installations", async (ITimingService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetInstallationsAsync(cancellationToken)).ToArray()));
        api.MapGet("/timing/installations/{id:guid}", async (Guid id,
            ITimingService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetInstallationAsync(id, cancellationToken)));
        api.MapPut("/timing/installations/{id:guid}", async (Guid id, InstallationView installation,
            ITimingService service, CancellationToken cancellationToken) =>
        {
            if (id != installation.Id)
            {
                return Results.BadRequest();
            }

            await service.UpdateInstallationAsync(installation, cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Installations);

        api.MapStatisticsEndpoints();
        api.MapRiderSessionEndpoints();
        api.MapExportEndpoints();
        api.MapStatisticsAdministrationEndpoints();
        api.MapTransponderManagementEndpoints();
        api.MapTransponderStatusEndpoints();
        api.MapTransponderOwnerEndpoints();
        api.MapInfrastructureAdministrationEndpoints();
        api.MapLoopHealthEndpoints();
        api.MapDeadLetterEndpoints();
        api.MapTranspondersSeenEndpoints();
        api.MapDernyTransponderEndpoints();
        api.MapLeaderboardExclusionEndpoints();
        api.MapFacilityConditionsAdminEndpoints();
        api.MapFacilityActivityEndpoints();
        api.MapAdminLookupEndpoints();

        api.MapGet("/debug/auth/token", async (IAuthDebugService service, CancellationToken cancellationToken) =>
            await service.GetAccessTokenInfoAsync(cancellationToken) is { } info ? Results.Ok(info) : Results.NotFound());

        api.MapGet("/profile/preferences/display", async (IDisplayPreferenceService preferences, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await preferences.GetAsync(cancellationToken));
        });
        api.MapPut("/profile/preferences/display", async (
            ProfileClientContracts.UpdateDisplayPreferenceRequest request,
            IDisplayPreferenceService preferences,
            CancellationToken cancellationToken) =>
            Results.Ok(await preferences.SaveAsync(new VeloTime.Module.Profiles.Interface.Data.UpdateDisplayPreferenceRequest(
                request.DistanceUnit, request.SpeedUnit, request.TimeMode, request.TimeZoneId, request.DateTimeCulture,
                request.HourCycle, request.DateFormat), cancellationToken)));
        api.MapPut("/profile/preferences/display/theme", async (
            VeloTime.Module.Profiles.Interface.Data.UpdateThemePreferenceRequest? request,
            IDisplayPreferenceService preferences,
            CancellationToken cancellationToken) =>
            !VeloTime.Module.Profiles.Interface.ProfileThemeModeCodes.IsSupportedMode(request?.ThemeMode)
                ? Results.BadRequest()
                : Results.Ok(await preferences.SaveThemeModeAsync(request!.ThemeMode!, cancellationToken)));
        api.MapGet("/profile/preferences/time-zones", async (IDisplayPreferenceService preferences, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await preferences.GetTimeZonesAsync(cancellationToken));
        });

        api.MapGet("/profile/preferences/home-facility", async (IHomeFacilityService preferences, CancellationToken cancellationToken) =>
            TypedResults.Ok(new VeloTime.Module.Profiles.Interface.Data.HomeFacilityPreferenceDTO(await preferences.GetAsync(cancellationToken))));
        api.MapPut("/profile/preferences/home-facility", async (
            VeloTime.Module.Profiles.Interface.Data.UpdateHomeFacilityPreferenceRequest? request,
            IHomeFacilityService preferences,
            CancellationToken cancellationToken) =>
            request is null || request.FacilityId == Guid.Empty
                ? Results.BadRequest()
                : Results.Ok(new VeloTime.Module.Profiles.Interface.Data.HomeFacilityPreferenceDTO(
                    await preferences.SaveAsync(request.FacilityId, cancellationToken))));

        api.MapGet("/profile/preferences/admin-facility", async (IAdminFacilityService preferences, CancellationToken cancellationToken) =>
            TypedResults.Ok(new VeloTime.Module.Profiles.Interface.Data.AdminFacilityPreferenceDTO(await preferences.GetAsync(cancellationToken))));
        api.MapPut("/profile/preferences/admin-facility", async (
            VeloTime.Module.Profiles.Interface.Data.UpdateAdminFacilityPreferenceRequest? request,
            IAdminFacilityService preferences,
            CancellationToken cancellationToken) =>
            request is null || request.FacilityId == Guid.Empty
                ? Results.BadRequest()
                : Results.Ok(new VeloTime.Module.Profiles.Interface.Data.AdminFacilityPreferenceDTO(
                    await preferences.SaveAsync(request.FacilityId, cancellationToken))));

        api.MapGet("/profile/username", async (IProfileService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetUsernameAsync(cancellationToken)));
        api.MapGet("/profile/accounts", async (IProfileService service, CancellationToken cancellationToken) =>
            TypedResults.Ok((await service.GetLinkedAccountsAsync(cancellationToken)).ToArray()));
        api.MapPost("/profile/accounts/{provider}/link", async (string provider, [Microsoft.AspNetCore.Mvc.FromBody] string redirectUri,
            HttpContext context, IProfileService service, CancellationToken cancellationToken) =>
        {
            var origin = new Uri($"{context.Request.Scheme}://{context.Request.Host}");
            if (string.IsNullOrWhiteSpace(redirectUri) || redirectUri.Contains('\\') ||
                !Uri.TryCreate(origin, redirectUri, out var redirect) ||
                redirect.Scheme != origin.Scheme || redirect.Authority != origin.Authority ||
                !string.IsNullOrEmpty(redirect.UserInfo))
            {
                return Results.BadRequest();
            }

            return Results.Ok(await service.GetLinkAccountAsync(redirect.AbsoluteUri, provider, cancellationToken));
        });
        api.MapDelete("/profile/accounts/{provider}", async (string provider,
            IProfileService service, CancellationToken cancellationToken) =>
        {
            await service.DeleteLinkedAccountAsync(provider, cancellationToken);
            return TypedResults.NoContent();
        });
        // Connected AI assistants (docs/mcp-server-plan.md, phase 4): the rider's own Keycloak account, read and removed
        // with the rider's token.
        api.MapGet("/profile/assistants", async (IProfileService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetAssistantConnectionAsync(cancellationToken)));
        api.MapDelete("/profile/assistants", async (IProfileService service, CancellationToken cancellationToken) =>
        {
            await service.DisconnectAssistantsAsync(cancellationToken);
            return TypedResults.NoContent();
        });
    }
}