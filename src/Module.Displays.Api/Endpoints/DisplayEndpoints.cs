using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Displays.Content;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Displays.Service;

namespace VeloTime.Module.Displays.Api.Endpoints;

public static class DisplayEndpoints
{
    /// <summary>Served on every asset response so that opening an SVG directly cannot run script.</summary>
    public const string AssetContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";
    public const string AssetCacheControl = "public, max-age=31536000, immutable";
    /// <summary>Base64 of the 1 MB cap plus JSON framing.</summary>
    private const long UploadRequestLimitBytes = 1_500_000;

    public static void MapDisplayEndpoints(this IEndpointRouteBuilder app)
    {
        var reader = app.MapGroup("").WithTags("Displays").AddEndpointFilter(Problems).AllowAnonymous();
        reader.MapGet(DisplayRoutes.BySlug, BySlug).WithName("GetPublicDisplay").ProducesProblem(404);
        reader.MapGet(DisplayRoutes.ContentBySlug, Content).WithName("GetPublicDisplayContent")
            .WithSummary("Composed live content of an enabled display, with a strong ETag; 304 on a matching If-None-Match")
            .Produces(StatusCodes.Status304NotModified).ProducesProblem(404);
        reader.MapGet(DisplayRoutes.AccessBySlug, AccessRule).WithName("GetPublicDisplayAccess")
            .WithSummary("Who may open an enabled display; the key only as a hash").ProducesProblem(404);
        reader.MapGet(DisplayRoutes.AssetContent, AssetContent).WithName("GetDisplayAssetContent")
            .Produces(StatusCodes.Status200OK, typeof(Stream), DisplayContentTypes.Png, DisplayContentTypes.Jpeg,
                DisplayContentTypes.WebP, DisplayContentTypes.Svg)
            .Produces(StatusCodes.Status304NotModified).ProducesProblem(404);

        var admin = app.MapGroup("").WithTags("DisplaysAdministration").AddEndpointFilter(Problems)
            .RequireAuthorization(AccessPolicies.Displays)
            .ProducesProblem(401).ProducesProblem(403);
        admin.MapGet(DisplayRoutes.Administration, List).WithName("ListDisplays");
        admin.MapPost(DisplayRoutes.Administration, Create).WithName("CreateDisplay")
            .ProducesValidationProblem().ProducesProblem(503);
        admin.MapPost(DisplayRoutes.Preview, Preview).WithName("PreviewDisplay").ProducesValidationProblem();
        admin.MapGet(DisplayRoutes.AdministrationItem, Get).WithName("GetDisplay").ProducesProblem(404);
        admin.MapPut(DisplayRoutes.AdministrationItem, Update).WithName("UpdateDisplay")
            .ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
        admin.MapDelete(DisplayRoutes.AdministrationItem, Delete).WithName("DeleteDisplay").ProducesProblem(404);
        admin.MapPost(DisplayRoutes.Duplicate, Duplicate).WithName("DuplicateDisplay")
            .ProducesValidationProblem().ProducesProblem(404).ProducesProblem(503);

        admin.MapGet(DisplayRoutes.FacilityAccess, GetFacilityAccess).WithName("GetFacilityScreenAccess");
        admin.MapPut(DisplayRoutes.FacilityAccess, UpdateFacilityAccess).WithName("UpdateFacilityScreenAccess")
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);

        admin.MapGet(DisplayRoutes.Assets, ListAssets).WithName("ListDisplayAssets");
        admin.MapPost(DisplayRoutes.Assets, Upload).WithName("UploadDisplayAsset")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(UploadRequestLimitBytes))
            .ProducesValidationProblem();
        admin.MapPut(DisplayRoutes.AssetItem, Rename).WithName("RenameDisplayAsset")
            .ProducesValidationProblem().ProducesProblem(404);
        admin.MapDelete(DisplayRoutes.AssetItem, DeleteAsset).WithName("DeleteDisplayAsset")
            .ProducesProblem(404).ProducesProblem(409);

        var references = app.MapGroup("/api/displays/references").WithTags("DisplaysReferences")
            .RequireAuthorization(AccessPolicies.References).ProducesProblem(401).ProducesProblem(403);
        references.MapGet("/facilities/{id:guid}/dependencies", FacilityDependencies).WithName("GetDisplayFacilityDependencies");
    }

    private static async Task<Ok<PublicDisplayDTO>> BySlug(string slug, DisplayService service, CancellationToken ct) =>
        TypedResults.Ok(await service.GetPublicAsync(slug, ct));

    private static async Task<Ok<DisplayAccessRuleDTO>> AccessRule(string slug, FacilityScreenAccessService service, CancellationToken ct) =>
        TypedResults.Ok(await service.GetRuleAsync(slug, ct));

    private static async Task<Ok<FacilityScreenAccessDTO>> GetFacilityAccess(Guid facilityId, FacilityScreenAccessService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.GetAsync(facilityId, await AccessOf(user, access, ct), ct));

    private static async Task<Ok<FacilityScreenAccessDTO>> UpdateFacilityAccess(Guid facilityId, UpdateFacilityScreenAccessRequest request,
        FacilityScreenAccessService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.UpdateAsync(facilityId, request, user.Author(), await AccessOf(user, access, ct), ct));

    /// <summary>Screens poll this every RefreshSeconds; no-cache makes them revalidate with If-None-Match.</summary>
    private static async Task<Results<Ok<DisplayContentDTO>, StatusCodeHttpResult>> Content(string slug, HttpContext http,
        DisplayService service, CancellationToken ct)
    {
        var content = await service.GetContentAsync(slug, ct);
        var etag = DisplayContentETag.Compute(content);
        var headers = http.Response.Headers;
        headers[HeaderNames.ETag] = etag;
        headers[HeaderNames.CacheControl] = "no-cache";
        if (DisplayContentETag.Matches(http.Request.Headers.IfNoneMatch, etag))
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        return TypedResults.Ok(content);
    }

    private static async Task<IResult> AssetContent(Guid id, HttpContext http, DisplayAssetService service, CancellationToken ct)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = AssetContentSecurityPolicy;
        var content = await service.ContentAsync(id, ct);
        if (content is null) throw new DisplayException(404, DisplayErrorCodes.NotFound);
        headers[HeaderNames.CacheControl] = AssetCacheControl;
        return TypedResults.Bytes(content.Bytes, content.ContentType, entityTag: new($"\"{content.Sha256}\""));
    }

    private static async Task<Ok<IReadOnlyList<DisplaySummaryDTO>>> List(Guid? facilityId, DisplayService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.ListAsync(await AccessOf(user, access, ct), facilityId, ct));

    private static async Task<Ok<DisplayAdministrationDTO>> Get(Guid id, DisplayService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.GetAsync(id, await AccessOf(user, access, ct), ct));

    private static async Task<Created<DisplayAdministrationDTO>> Create(DisplayDraftDTO request, DisplayService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        var result = await service.CreateAsync(request, user.Author(), await AccessOf(user, access, ct), ct);
        return TypedResults.Created(DisplayRoutes.DisplayPath(result.Id), result);
    }

    private static async Task<Ok<DisplayContentDTO>> Preview(DisplayDraftDTO request, DisplayService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.PreviewAsync(request, await AccessOf(user, access, ct), ct));

    private static async Task<Ok<DisplayAdministrationDTO>> Update(Guid id, UpdateDisplayRequest request, DisplayService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.UpdateAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<NoContent> Delete(Guid id, DisplayService service, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken ct)
    {
        await service.DeleteAsync(id, await AccessOf(user, access, ct), ct);
        return TypedResults.NoContent();
    }

    private static async Task<Created<DisplayAdministrationDTO>> Duplicate(Guid id, DuplicateDisplayRequest request,
        DisplayService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        var result = await service.DuplicateAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct);
        return TypedResults.Created(DisplayRoutes.DisplayPath(result.Id), result);
    }

    /// <summary>Images are shared by every screen: any Displays.Admin holder may list and upload them.</summary>
    private static async Task<Ok<IReadOnlyList<DisplayAssetDTO>>> ListAssets(DisplayAssetService service, CancellationToken ct) =>
        TypedResults.Ok(await service.ListAsync(ct));

    private static async Task<Created<DisplayAssetUploadDTO>> Upload(UploadDisplayAssetRequest request, DisplayAssetService service,
        CancellationToken ct)
    {
        var result = await service.UploadAsync(request, ct);
        return TypedResults.Created(DisplayRoutes.AssetContentPath(result.Asset.Id), result);
    }

    private static async Task<Ok<DisplayAssetDTO>> Rename(Guid id, RenameDisplayAssetRequest request, DisplayAssetService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.RenameAsync(id, request, await AccessOf(user, access, ct), ct));

    private static async Task<NoContent> DeleteAsset(Guid id, DisplayAssetService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct)
    {
        await service.DeleteAsync(id, await AccessOf(user, access, ct), ct);
        return TypedResults.NoContent();
    }

    /// <summary>The facilities the caller holds <c>displays.manage</c> on (null: the platform).</summary>
    private static async Task<DisplayAccess> AccessOf(ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        new((await access.GetAsync(user, ct)).ObjectsWith(AccessPermissions.DisplaysManage, AccessObjectTypes.Facility));

    private static async Task<Ok<DependencySummary>> FacilityDependencies(Guid id, DisplayService service, CancellationToken ct) =>
        TypedResults.Ok(await service.FacilityDependenciesAsync(id, ct));

    /// <summary>Who saved: the Keycloak username, else name, else subject.</summary>
    private static string? Author(this ClaimsPrincipal user)
    {
        var author = user.FindFirst("preferred_username")?.Value ?? user.FindFirst("name")?.Value ?? user.FindFirst("sub")?.Value;
        return author is { Length: > 200 } ? author[..200] : author;
    }

    /// <summary>Maps domain failures to ProblemDetails with a stable <c>code</c>, and validation to a ValidationProblem.</summary>
    private static async ValueTask<object?> Problems(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (DisplayValidationException e)
        {
            return TypedResults.ValidationProblem(e.Errors.ToDictionary(), extensions: Code(DisplayErrorCodes.Invalid));
        }
        catch (DisplayException e)
        {
            var extensions = Code(e.Code);
            foreach (var (key, value) in e.Extensions) extensions[key] = value;
            return TypedResults.Problem(statusCode: e.StatusCode, title: e.Code, extensions: extensions);
        }
    }

    private static Dictionary<string, object?> Code(string code) => new() { ["code"] = code };
}
