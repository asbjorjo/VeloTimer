using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// The info-screen admin routes for WebAssembly rendering (docs/info-screens-plan.md, "Admin UI"): the same paths as
/// the Displays admin API, relayed with the user's token. Cookie-authenticated, <c>Displays.Admin</c>, antiforgery on
/// writes, never cached. Problems keep the API's <c>code</c>, validation <c>errors</c> and <c>displays</c> references.
/// </summary>
internal static class DisplayAdministrationBffEndpoints
{
    internal const string Root = "/api/admin/displays";

    internal static void MapDisplayAdministrationBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(Root).RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme,
            Policy = AccessPolicies.Displays
        }).ExcludeFromDescription();
        admin.AddEndpointFilter(Guard);
        admin.MapGet("", (Guid? facilityId, IDisplaysAdministrationService displays, CancellationToken ct) =>
            displays.ListAsync(facilityId, ct));
        admin.MapPost("", async (DisplayDraftDTO body, IDisplaysAdministrationService displays, CancellationToken ct) =>
        {
            var created = await displays.CreateAsync(body, ct);
            return Results.Created($"{Root}/{created.Id}", created);
        });
        admin.MapPost("/preview", (DisplayDraftDTO body, IDisplaysAdministrationService displays, CancellationToken ct) =>
            displays.PreviewAsync(body, ct));
        admin.MapGet("/assets", (IDisplaysAdministrationService displays, CancellationToken ct) => displays.ListAssetsAsync(ct));
        admin.MapPost("/assets", async (UploadDisplayAssetRequest body, IDisplaysAdministrationService displays, CancellationToken ct) =>
        {
            var uploaded = await displays.UploadAssetAsync(body, ct);
            return Results.Created($"{Root}/assets/{uploaded.Asset.Id}", uploaded);
        });
        admin.MapPut("/assets/{id:guid}", (Guid id, RenameDisplayAssetRequest body, IDisplaysAdministrationService displays, CancellationToken ct) =>
            displays.RenameAssetAsync(id, body, ct));
        admin.MapDelete("/assets/{id:guid}", async (Guid id, IDisplaysAdministrationService displays, CancellationToken ct) =>
        {
            await displays.DeleteAssetAsync(id, ct);
            return Results.NoContent();
        });
        admin.MapGet("/facility-access/{facilityId:guid}", (Guid facilityId, IDisplaysAdministrationService displays, CancellationToken ct) =>
            displays.GetFacilityAccessAsync(facilityId, ct));
        admin.MapPut("/facility-access/{facilityId:guid}", (Guid facilityId, UpdateFacilityScreenAccessRequest body, IDisplaysAdministrationService displays, CancellationToken ct) =>
            displays.UpdateFacilityAccessAsync(facilityId, body, ct));
        // The admin's own address as info screens would see it; null when the gateway passes on only a private one.
        admin.MapGet("/client-address", (HttpContext http) => Results.Ok(new { address = DisplayScreenEndpoints.PublicClientAddress(http) }));
        admin.MapGet("/{id:guid}", (Guid id, IDisplaysAdministrationService displays, CancellationToken ct) => displays.GetAsync(id, ct));
        admin.MapPut("/{id:guid}", (Guid id, UpdateDisplayRequest body, IDisplaysAdministrationService displays, CancellationToken ct) =>
            displays.UpdateAsync(id, body, ct));
        admin.MapDelete("/{id:guid}", async (Guid id, IDisplaysAdministrationService displays, CancellationToken ct) =>
        {
            await displays.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        admin.MapPost("/{id:guid}/duplicate", async (Guid id, DuplicateDisplayRequest body, IDisplaysAdministrationService displays, CancellationToken ct) =>
        {
            var copy = await displays.DuplicateAsync(id, body, ct);
            return Results.Created($"{Root}/{copy.Id}", copy);
        });
    }

    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            if (!HttpMethods.IsGet(http.Request.Method))
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            return await next(context);
        }
        catch (AntiforgeryValidationException) { return Problem(400, DisplayUiCodes.RequestFailed); }
        catch (DisplayUiException e) { return Problem(e); }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        { return Problem(503, DisplayErrorCodes.DependencyUnavailable); }
        catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
        { return Problem(503, DisplayErrorCodes.DependencyUnavailable); }
    }

    internal static IResult Problem(DisplayUiException e)
    {
        if (e.Status == 400 && e.Errors.Count > 0)
            return Results.ValidationProblem(e.Errors.ToDictionary(pair => pair.Key, pair => pair.Value), statusCode: 400,
                extensions: new Dictionary<string, object?> { ["code"] = e.Code });
        var extensions = new Dictionary<string, object?> { ["code"] = e.Code };
        if (e.References.Count > 0) extensions["displays"] = e.References;
        return Results.Problem(statusCode: e.Status, extensions: extensions);
    }

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
