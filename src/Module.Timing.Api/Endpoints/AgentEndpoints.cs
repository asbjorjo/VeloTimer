using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.RateLimiting;
using VeloTime.Agent.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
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
        // Remote configuration (docs/agent-remote-configuration-plan.md, sections 2 and 4), with the agent secret as bearer.
        agents.MapPut("/configuration/schema", ReportConfigurationSchema).WithName("ReportAgentConfigurationSchema")
            .WithSummary("Stores the agent's settings schema, one JSON Schema per section. Send the agent secret as a bearer token.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity).Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(TokenPolicy);
        agents.MapGet("/configuration", GetConfiguration).WithName("GetAgentConfiguration")
            .WithSummary("The agent's configuration, secrets included. Send the agent secret as a bearer token; If-None-Match with the last ETag answers 304 when unchanged.")
            .Produces<AgentConfigurationV1>().Produces(StatusCodes.Status304NotModified).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(TokenPolicy);
        agents.MapPost("/configuration/status", ReportConfigurationStatus).WithName("ReportAgentConfigurationStatus")
            .WithSummary("Records what the agent did with a configuration version. Send the agent secret as a bearer token.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity).Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(TokenPolicy);
    }

    private static async Task<Installation?> AuthenticateAsync(HttpRequest http, AgentRegistrationService registrations,
        CancellationToken cancellationToken)
    {
        var authorization = http.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        if (!authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || authorization.Length > scheme.Length + 128)
            return null;
        return await registrations.AuthenticateAgentAsync(authorization[scheme.Length..], cancellationToken);
    }

    private const string UnknownSecret = "The agent secret is unknown or revoked. Ask the administrator for a new enrollment code.";

    private static async Task<IResult> ReportConfigurationSchema(HttpRequest http, AgentConfigurationSchemaReportV1 report,
        AgentRegistrationService registrations, AgentConfigurationService configurations, CancellationToken cancellationToken)
    {
        if (await AuthenticateAsync(http, registrations, cancellationToken) is not { } installation) return Refused(UnknownSecret);
        try
        {
            await configurations.ReportSchemaAsync(installation.Id, report, cancellationToken);
            return TypedResults.NoContent();
        }
        catch (AgentConfigurationValidationException exception)
        {
            return Invalid(exception);
        }
    }

    private static async Task<IResult> GetConfiguration(HttpRequest http, AgentRegistrationService registrations,
        AgentConfigurationService configurations, CancellationToken cancellationToken)
    {
        if (await AuthenticateAsync(http, registrations, cancellationToken) is not { } installation) return Refused(UnknownSecret);
        AgentConfigurationV1 configuration;
        try
        {
            configuration = await configurations.GetForAgentAsync(installation.Id, cancellationToken);
        }
        catch (AgentSecretStorageUnavailableException exception)
        {
            // The agent keeps its cached configuration and retries.
            return TypedResults.Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        var etag = $"\"{configuration.Version}\"";
        http.HttpContext.Response.Headers.ETag = etag;
        http.HttpContext.Response.Headers.CacheControl = "no-store";
        if (http.Headers.IfNoneMatch.Any(value => value == etag)) return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        return TypedResults.Ok(configuration);
    }

    private static async Task<IResult> ReportConfigurationStatus(HttpRequest http, AgentConfigurationStatusV1 status,
        AgentRegistrationService registrations, AgentConfigurationService configurations, CancellationToken cancellationToken)
    {
        if (await AuthenticateAsync(http, registrations, cancellationToken) is not { } installation) return Refused(UnknownSecret);
        try
        {
            await configurations.ReportStatusAsync(installation.Id, status, cancellationToken);
            return TypedResults.NoContent();
        }
        catch (AgentConfigurationValidationException exception)
        {
            return Invalid(exception);
        }
    }

    internal static IResult Invalid(AgentConfigurationValidationException exception) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["configuration"] = [.. exception.Errors] },
            title: "The agent configuration is not valid.", statusCode: StatusCodes.Status422UnprocessableEntity);

    private static async Task<Results<Ok<AgentEnrollmentDTO>, ProblemHttpResult>> Enroll(AgentEnrollRequest request,
        AgentRegistrationService registrations, AgentTokenIssuer tokens, CancellationToken cancellationToken)
    {
        // A VT1 code carries the API address (up to a few hundred characters); a bare secret is 26.
        if (string.IsNullOrWhiteSpace(request.EnrollmentCode) || request.EnrollmentCode.Length > 512)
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
