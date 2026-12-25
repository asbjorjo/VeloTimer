using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Module.Timing.Api.Endpoints;

/// <summary>Dead-letter review for operators (docs/guides/administration.md "Dead-lettered messages").</summary>
internal static class DeadLetterEndpoints
{
    internal static void MapDeadLetterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var deadLetters = endpoints.MapGroup("/dead-letters").RequireAuthorization(AccessPolicies.Messaging).WithTags(["DeadLetters"])
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        deadLetters.MapGet("", GetQueues).WithName("GetDeadLetterQueues")
            .WithSummary("Every declared subscription, of all services, with its number of dead-lettered messages");
        deadLetters.MapGet("{topic}/{subscription}", GetPage).WithName("GetDeadLetters").ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Dead-lettered messages of one subscription, oldest first, without their bodies");
        deadLetters.MapGet("{topic}/{subscription}/{sequenceNumber:long}", Get).WithName("GetDeadLetter")
            .WithSummary("One dead-lettered message with its body and properties");
        deadLetters.MapPost("{topic}/{subscription}/resubmit", Resubmit).WithName("ResubmitDeadLetters").ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Sends messages to their topic again and removes them from the dead-letter queue");
        deadLetters.MapPost("{topic}/{subscription}/delete", Delete).WithName("DeleteDeadLetters").ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Deletes messages from the dead-letter queue for good");
    }

    private static async Task<Results<Ok<IReadOnlyList<DeadLetterQueueDTO>>, ProblemHttpResult>> GetQueues([FromServices] DeadLetterService service,
        CancellationToken cancellationToken)
    {
        try { return TypedResults.Ok(await service.GetQueuesAsync(cancellationToken)); }
        catch (DeadLettersUnavailableException exception) { return Unavailable(exception); }
    }

    private static async Task<Results<Ok<DeadLetterPage>, NotFound, ProblemHttpResult>> GetPage(string topic, string subscription,
        [FromServices] DeadLetterService service, CancellationToken cancellationToken, long from = 0, int take = 100)
    {
        if (DeadLetterService.Find(topic, subscription) is not { } queue) return TypedResults.NotFound();
        if (from < 0 || take is < 1 or > DeadLetterService.MaxPageSize)
            return TypedResults.Problem(detail: $"from must not be negative and take must be 1 to {DeadLetterService.MaxPageSize}.", statusCode: 400);
        try { return TypedResults.Ok(await service.GetPageAsync(queue, from, take, cancellationToken)); }
        catch (DeadLettersUnavailableException exception) { return Unavailable(exception); }
    }

    private static async Task<Results<Ok<DeadLetterDetailDTO>, NotFound, ProblemHttpResult>> Get(string topic, string subscription, long sequenceNumber,
        [FromServices] DeadLetterService service, CancellationToken cancellationToken)
    {
        if (DeadLetterService.Find(topic, subscription) is not { } queue) return TypedResults.NotFound();
        try { return await service.GetAsync(queue, sequenceNumber, cancellationToken) is { } message ? TypedResults.Ok(message) : TypedResults.NotFound(); }
        catch (DeadLettersUnavailableException exception) { return Unavailable(exception); }
    }

    private static Task<Results<Ok<DeadLetterActionResult>, NotFound, ProblemHttpResult>> Resubmit(string topic, string subscription,
        DeadLetterActionRequest request, ClaimsPrincipal user, [FromServices] DeadLetterService service, CancellationToken cancellationToken) =>
        Act(topic, subscription, request, (queue, numbers) =>
            service.ResubmitAsync(queue, numbers, AdministrationAuthorization.UserId(user), cancellationToken));

    private static Task<Results<Ok<DeadLetterActionResult>, NotFound, ProblemHttpResult>> Delete(string topic, string subscription,
        DeadLetterActionRequest request, ClaimsPrincipal user, [FromServices] DeadLetterService service, CancellationToken cancellationToken) =>
        Act(topic, subscription, request, (queue, numbers) =>
            service.DeleteAsync(queue, numbers, AdministrationAuthorization.UserId(user), cancellationToken));

    private static async Task<Results<Ok<DeadLetterActionResult>, NotFound, ProblemHttpResult>> Act(string topic, string subscription,
        DeadLetterActionRequest request, Func<VeloTime.Module.Common.Operations.DeadLetterSubscription, IReadOnlyCollection<long>, Task<DeadLetterActionResult>> action)
    {
        if (DeadLetterService.Find(topic, subscription) is not { } queue) return TypedResults.NotFound();
        if (request.SequenceNumbers is not { Count: > 0 and <= DeadLetterActionRequest.MaxMessages } numbers)
            return TypedResults.Problem(detail: $"Name 1 to {DeadLetterActionRequest.MaxMessages} messages.", statusCode: 400);
        try { return TypedResults.Ok(await action(queue, numbers)); }
        catch (DeadLettersUnavailableException exception) { return Unavailable(exception); }
    }

    private static ProblemHttpResult Unavailable(DeadLettersUnavailableException exception) =>
        TypedResults.Problem(detail: exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
}
