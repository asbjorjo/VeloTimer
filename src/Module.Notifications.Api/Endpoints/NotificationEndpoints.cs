using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Notifications.Api.Identity;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Notifications.Service;

namespace VeloTime.Module.Notifications.Api.Endpoints;

public static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var reader = app.MapGroup("").WithTags("Notifications").AddEndpointFilter(Problems);
        reader.MapGet(NotificationRoutes.Active, Active).AllowAnonymous().WithName("GetActiveNotifications");
        reader.MapPut(NotificationRoutes.Hide, Hide).RequireAuthorization().WithName("HideNotification")
            .Produces(204).ProducesValidationProblem().ProducesProblem(400).ProducesProblem(401);
        reader.MapDelete(NotificationRoutes.Hide, Unhide).RequireAuthorization().WithName("UnhideNotification")
            .Produces(204).ProducesProblem(401);

        var admin = app.MapGroup("").WithTags("NotificationsAdministration").AddEndpointFilter(Problems)
            .RequireAuthorization(NotificationAuthorization.AdministrationPolicy)
            .ProducesProblem(401).ProducesProblem(403);
        admin.MapGet(NotificationRoutes.Administration, List).WithName("ListNotifications");
        admin.MapGet(NotificationRoutes.AdministrationItem, Get).WithName("GetNotification").ProducesProblem(404);
        admin.MapPost(NotificationRoutes.Administration, Create).WithName("CreateNotification").ProducesValidationProblem().ProducesProblem(503);
        admin.MapPut(NotificationRoutes.AdministrationItem, Update).WithName("UpdateNotification")
            .ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
        admin.MapPost(NotificationRoutes.End, End).WithName("EndNotification").ProducesProblem(404).ProducesProblem(409);

        // Service clients (notifications.send): a notice to one user in the caller's realm.
        app.MapGroup("").WithTags("NotificationsSystem").AddEndpointFilter(Problems)
            .RequireAuthorization(NotificationAuthorization.SendPolicy)
            .MapPut(NotificationRoutes.SendToUser, SendToUser).WithName("SendUserNotification")
            .ProducesValidationProblem().ProducesProblem(401).ProducesProblem(403).ProducesProblem(409);

        // Facilities checks for open notices before deleting a facility.
        app.MapGroup("").WithTags("NotificationsReferences").RequireAuthorization(AccessPolicies.References)
            .MapGet(NotificationRoutes.FacilityDependencies, FacilityDependencies).WithName("GetNotificationFacilityDependencies")
            .ProducesProblem(401).ProducesProblem(403);
    }

    private static async Task<Ok<DependencySummary>> FacilityDependencies(Guid id, NotificationService service, CancellationToken ct) =>
        TypedResults.Ok(await service.FacilityDependenciesAsync(id, ct));

    private static async Task<Results<Created, NoContent, UnauthorizedHttpResult>> SendToUser(Guid id, SendUserNotificationRequest request,
        NotificationService service, ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.FindFirst("iss")?.Value is not { Length: > 0 } issuer) return TypedResults.Unauthorized();
        return await service.SendToUserAsync(id, issuer, request, ct)
            ? TypedResults.Created($"/api/system/notifications/{id}")
            : TypedResults.NoContent();
    }

    /// <summary>Global notices plus notices about each <c>facilityId</c> given (repeatable, at most ten are used).</summary>
    private static async Task<Ok<ActiveNotificationsDTO>> Active(NotificationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, [FromQuery(Name = NotificationRoutes.FacilityQuery)] Guid[]? facilityId, CancellationToken ct) =>
        TypedResults.Ok(await service.ActiveAsync(await user.ReaderAsync(access, ct), ct, facilityId));

    private static async Task<IResult> Hide(Guid id, HideNotificationRequest request, NotificationService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        if (await user.ReaderAsync(access, ct) is not { } reader) return TypedResults.Unauthorized();
        await service.HideAsync(id, reader, request.For, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Unhide(Guid id, NotificationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct)
    {
        if (await user.ReaderAsync(access, ct) is not { } reader) return TypedResults.Unauthorized();
        await service.UnhideAsync(id, reader, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<IReadOnlyList<NotificationAdministrationDTO>>> List(NotificationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.ListAsync(ct, await user.ManagerAsync(access, ct)));

    private static async Task<Ok<NotificationAdministrationDTO>> Get(Guid id, NotificationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.GetAsync(id, ct, await user.ManagerAsync(access, ct)));

    private static async Task<Created<NotificationAdministrationDTO>> Create(CreateNotificationRequest request,
        NotificationService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        var result = await service.CreateAsync(request, ct, await user.ManagerAsync(access, ct));
        return TypedResults.Created($"/api/admin/notifications/{result.Id}", result);
    }

    private static async Task<Ok<NotificationAdministrationDTO>> Update(Guid id, UpdateNotificationRequest request,
        NotificationService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.UpdateAsync(id, request, ct, await user.ManagerAsync(access, ct)));

    private static async Task<Ok<NotificationAdministrationDTO>> End(Guid id, EndNotificationRequest request,
        NotificationService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.EndAsync(id, request, ct, await user.ManagerAsync(access, ct)));

    /// <summary>Maps domain failures to ProblemDetails with a stable <c>code</c>, and validation to a ValidationProblem.</summary>
    internal static async ValueTask<object?> Problems(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (NotificationValidationException e)
        {
            return TypedResults.ValidationProblem(e.Errors.ToDictionary(), extensions: Code(NotificationErrorCodes.Invalid));
        }
        catch (NotificationException e)
        {
            return TypedResults.Problem(statusCode: e.StatusCode, title: e.Code, extensions: Code(e.Code));
        }
    }

    private static Dictionary<string, object?> Code(string code) => new() { ["code"] = code };
}
