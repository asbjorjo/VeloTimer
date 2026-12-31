using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Notifications.Service;

namespace VeloTime.Module.Notifications.Api.Endpoints;

public static class BugReportEndpoints
{
    public static void MapBugReportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("").WithTags("BugReports").AddEndpointFilter(NotificationEndpoints.Problems).RequireAuthorization()
            .MapPost(BugReportRoutes.Create, Create).WithName("CreateBugReport")
            .ProducesValidationProblem().ProducesProblem(401).ProducesProblem(409).ProducesProblem(429);

        var admin = app.MapGroup("").WithTags("BugReportsAdministration").AddEndpointFilter(NotificationEndpoints.Problems)
            .RequireAuthorization(AccessPolicies.BugReports).ProducesProblem(401).ProducesProblem(403);
        admin.MapGet(BugReportRoutes.Administration, List).WithName("ListBugReports");
        admin.MapPut(BugReportRoutes.Handled, SetHandled).WithName("SetBugReportHandled").ProducesProblem(404).ProducesProblem(409);
        admin.MapDelete(BugReportRoutes.AdministrationItem, Delete).WithName("DeleteBugReport").ProducesProblem(409);
    }

    private static async Task<Results<Created, UnauthorizedHttpResult>> Create(CreateBugReportRequest request, BugReportService service,
        ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.FindFirst("iss")?.Value is not { Length: > 0 } issuer || user.FindFirst("sub")?.Value is not { Length: > 0 } subject)
            return TypedResults.Unauthorized();
        var name = new[] { user.FindFirst("name")?.Value, user.FindFirst("preferred_username")?.Value }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        await service.CreateAsync(issuer, subject, name, request, ct);
        return TypedResults.Created($"{BugReportRoutes.Administration}/{request.Id}");
    }

    private static async Task<Ok<IReadOnlyList<BugReportDTO>>> List(BugReportService service, CancellationToken ct, bool handled = false) =>
        TypedResults.Ok(await service.ListAsync(handled, ct));

    private static async Task<NoContent> SetHandled(Guid id, SetBugReportHandledRequest request, BugReportService service, CancellationToken ct)
    {
        await service.SetHandledAsync(id, request.Handled, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> Delete(Guid id, BugReportService service, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }
}
