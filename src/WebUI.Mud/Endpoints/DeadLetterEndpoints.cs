using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class DeadLetterEndpoints
{
    internal static void MapDeadLetterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var deadLetters = endpoints.MapGroup("/admin/dead-letters").RequireAuthorization(AccessPolicies.Messaging);
        deadLetters.MapGet("", async ([FromServices] IDeadLetterService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetQueuesAsync(cancellationToken)));
        deadLetters.MapGet("/{topic}/{subscription}", async (string topic, string subscription, [FromServices] IDeadLetterService service,
            CancellationToken cancellationToken, long from = 0, int take = 100) =>
            Results.Ok(await service.GetPageAsync(topic, subscription, from, take, cancellationToken)));
        deadLetters.MapGet("/{topic}/{subscription}/{sequenceNumber:long}", async (string topic, string subscription, long sequenceNumber,
            [FromServices] IDeadLetterService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(topic, subscription, sequenceNumber, cancellationToken)));
        deadLetters.MapPost("/{topic}/{subscription}/resubmit", async (string topic, string subscription, DeadLetterActionRequest request,
            [FromServices] IDeadLetterService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.ResubmitAsync(topic, subscription, request.SequenceNumbers ?? [], cancellationToken)));
        deadLetters.MapPost("/{topic}/{subscription}/delete", async (string topic, string subscription, DeadLetterActionRequest request,
            [FromServices] IDeadLetterService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.DeleteAsync(topic, subscription, request.SequenceNumbers ?? [], cancellationToken)));
    }
}
