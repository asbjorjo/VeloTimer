using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using ModelContextProtocol.Protocol;
using VeloTime.Mcp;
using VeloTime.Mcp.Tools;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;

// The VeloTime MCP server (docs/mcp-server-plan.md): read-only tools over the domain APIs for AI assistants. Phase 1
// accepts personal access tokens with the mcp:read scope only; OAuth through Keycloak follows in phase 2.
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Tokens are checked with Access (GET /api/access/me/token) on every request, so a revoked token stops at once.
builder.Services.AddAdministrationAuthorization();
builder.Services.AddScoped<IPersonalTokenResolver, HttpPersonalTokenResolver>();
builder.Services.AddAuthentication(PersonalTokenAuthentication.Scheme)
    .AddScheme<AuthenticationSchemeOptions, PersonalTokenAuthenticationHandler>(PersonalTokenAuthentication.Scheme, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(McpServer.Policy, policy => policy.RequireAuthenticatedUser()
        .RequireClaim(PersonalTokenAuthentication.ScopeClaim, PersonalTokenScopes.McpRead));

// Per caller: 60 tool calls a minute and 5 at once (docs/mcp-server-plan.md "Safety and limits").
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "10";
        return ValueTask.CompletedTask;
    };
    options.AddPolicy(McpServer.RateLimit, context =>
    {
        var caller = AdministrationAuthorization.UserId(context.User)?.ToString() ?? "anonymous";
        return RateLimitPartition.Get(caller, _ => new McpCallerLimiter());
    });
});

builder.Services.AddVeloTimeApis();
builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "velotime", Title = "VeloTime", Version = McpServer.Version };
        options.ServerInstructions = McpServer.Instructions;
    })
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<RiderTools>()
    .WithTools<TrackTools>();

var app = builder.Build();

app.UseMcpClientAddressLimit();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapDefaultEndpoints();
app.MapMcp("/").RequireAuthorization(McpServer.Policy).RequireRateLimiting(McpServer.RateLimit);

app.Run();

public partial class Program;
