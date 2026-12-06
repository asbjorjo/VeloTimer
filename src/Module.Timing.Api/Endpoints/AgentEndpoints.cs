using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.RateLimiting;
using VeloTime.Agent.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Endpoints;

/// <summary>
/// Agent enrollment and token service (docs/agent-onboarding-plan.md, section 3). Anonymous: the enrollment code and the
/// agent secret are the credentials. Rate limited per client address.
/// </summary>
internal static class AgentEndpoints
{
    internal const string EnrollPolicy = "agent-enroll";
    internal const string TokenPolicy = "agent-token";

    internal static IServiceCollection AddAgentEndpointRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var enrollPerMinute = configuration.GetValue("Agents:EnrollRequestsPerMinute", 10);
        var tokenPerMinute = configuration.GetValue("Agents:TokenRequestsPerMinute", 60);
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(EnrollPolicy, context => Window(context, EnrollPolicy, enrollPerMinute));
            options.AddPolicy(TokenPolicy, context => Window(context, TokenPolicy, tokenPerMinute));
        });
        return services;
    }

    private static RateLimitPartition<string> Window(HttpContext context, string policy, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter($"{policy}:{ClientAddress(context)}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });

    /// <summary>
    /// The caller's address. Behind the gateway the connection comes from the gateway, which appends the client address
    /// as the last <c>X-Forwarded-For</c> entry; earlier entries are the client's own claims and are ignored.
    /// </summary>
    internal static string ClientAddress(HttpContext context)
    {
        var forwarded = context.Request.Headers["X-Forwarded-For"].ToString();
        var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return last is not null && IPAddress.TryParse(last, out var address)
            ? address.ToString()
            : context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    internal static void MapAgentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var agents = endpoints.MapGroup("/agents").AllowAnonymous().WithTags(["Agents"]);
        agents.MapPost("/enroll", Enroll).WithName("EnrollAgent")
            .WithSummary("Trades a one-time enrollment code for the agent's long-lived secret")
            .ProducesProblem(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(EnrollPolicy);
        agents.MapPost("/token", Token).WithName("GetAgentTokens")
            .WithSummary("Service Bus tokens for an enrolled agent: send on the agent topic, listen on its control subscription. Send the agent secret as a bearer token.")
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(TokenPolicy);
    }

    private static async Task<Results<Ok<AgentEnrollmentDTO>, ProblemHttpResult>> Enroll(AgentEnrollRequest request,
        AgentRegistrationService registrations, AgentTokenIssuer tokens, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.EnrollmentCode) || request.EnrollmentCode.Length > 64)
            return Refused("The enrollment code is not valid.");
        var enrollment = await registrations.EnrollAsync(request.EnrollmentCode, cancellationToken);
        if (enrollment is null)
            return Refused("The enrollment code is unknown, expired or already used. Ask the administrator for a new code.");
        return TypedResults.Ok(new AgentEnrollmentDTO
        {
            AgentId = enrollment.Installation.AgentId,
            AgentSecret = enrollment.AgentSecret,
            FullyQualifiedNamespace = tokens.FullyQualifiedNamespace,
            AgentTopic = AgentTokenIssuer.AgentTopic,
            ControlTopic = AgentControl.Topic,
            ControlSubscription = enrollment.Installation.AgentId
        });
    }

    private static async Task<Results<Ok<AgentTokensDTO>, ProblemHttpResult>> Token(HttpRequest http,
        AgentRegistrationService registrations, AgentTokenIssuer tokens, Metrics metrics, CancellationToken cancellationToken)
    {
        var authorization = http.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        if (!authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || authorization.Length > scheme.Length + 128)
            return Refused("Send the agent secret as a bearer token.");
        if (!tokens.IsConfigured)
            return TypedResults.Problem("The token service is not configured yet. Retry later.", statusCode: StatusCodes.Status503ServiceUnavailable);
        var installation = await registrations.AuthenticateAgentAsync(authorization[scheme.Length..], cancellationToken);
        if (installation is null)
            return Refused("The agent secret is unknown or revoked. Ask the administrator for a new enrollment code.");
        var issued = tokens.Issue(installation.AgentId);
        metrics.AgentTokensIssued();
        return TypedResults.Ok(new AgentTokensDTO
        {
            AgentId = installation.AgentId,
            FullyQualifiedNamespace = issued.FullyQualifiedNamespace,
            AgentTopic = AgentTokenIssuer.AgentTopic,
            ControlTopic = AgentControl.Topic,
            ControlSubscription = installation.AgentId,
            Send = new AgentSasTokenDTO { Token = issued.Send.Token, ExpiresAtUtc = issued.Send.ExpiresAtUtc },
            Listen = new AgentSasTokenDTO { Token = issued.Listen.Token, ExpiresAtUtc = issued.Listen.ExpiresAtUtc }
        });
    }

    private static ProblemHttpResult Refused(string detail) =>
        TypedResults.Problem(detail, statusCode: StatusCodes.Status401Unauthorized);
}
