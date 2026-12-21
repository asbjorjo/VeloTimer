using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Protocol;
using VeloTime.Mcp;
using VeloTime.Mcp.Tools;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;

// The VeloTime MCP server (docs/mcp-server-plan.md): read-only tools over the domain APIs for AI assistants. Phase 1
// accepts personal access tokens with the mcp:read scope; phase 2 adds sign-in through Keycloak (McpOAuth.cs).
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Personal access tokens are checked with Access (GET /api/access/me/token); a revoked token stops within 30 seconds.
builder.Services.AddAdministrationAuthorization();
builder.Services.AddScoped<IPersonalTokenResolver, HttpPersonalTokenResolver>();
builder.Services.Configure<McpOAuthOptions>(builder.Configuration.GetSection(McpOAuthOptions.Section));
var oauth = builder.Configuration.GetSection(McpOAuthOptions.Section).Get<McpOAuthOptions>() ?? new McpOAuthOptions();
var authentication = builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = McpServer.CallerScheme;
        options.DefaultChallengeScheme = McpServer.ChallengeScheme;
    })
    .AddScheme<AuthenticationSchemeOptions, PersonalTokenAuthenticationHandler>(PersonalTokenAuthentication.Scheme, null)
    .AddPolicyScheme(McpServer.CallerScheme, null, options => options.ForwardDefaultSelector = context =>
        oauth.Enabled && !PersonalTokenFormat.LooksLikeToken(PersonalTokenAuthentication.BearerValue(context.Request))
            ? McpOAuthOptions.Scheme
            : PersonalTokenAuthentication.Scheme)
    // With OAuth on, a 401 names the Protected Resource Metadata so clients find Keycloak (RFC 9728). A personal token
    // that could not be checked is a 503 from its own scheme instead: signing in again would not help.
    .AddPolicyScheme(McpServer.ChallengeScheme, null, options => options.ForwardDefaultSelector = context =>
        oauth.Enabled && !PersonalTokenAuthentication.CouldNotBeChecked(context)
            ? McpAuthenticationDefaults.AuthenticationScheme
            : PersonalTokenAuthentication.Scheme);
if (oauth.Enabled)
{
    // The realm issuer, as the APIs see it (ConnectionStrings:keycloak); Mcp:OAuth:AuthorizationServer overrides it
    // where that address is not the public one.
    var issuer = builder.Configuration.GetConnectionString("keycloak")
                 ?? throw new InvalidOperationException("Mcp:OAuth needs ConnectionStrings:keycloak (the Keycloak realm issuer).");
    var authorizationServer = builder.Configuration[$"{McpOAuthOptions.Section}:AuthorizationServer"] ?? issuer;
    authentication
        .AddKeycloakJwtBearer("keycloak", "velotime", McpOAuthOptions.Scheme, options =>
        {
            options.Authority = issuer;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.ValidIssuer = issuer;
            // Only tokens issued for this server (the velotime-mcp client scope's audience), never the APIs' tokens.
            options.TokenValidationParameters.ValidAudience = oauth.Resource;
            options.TokenValidationParameters.IgnoreTrailingSlashWhenValidatingAudience = false;
        })
        .AddMcp(options => options.ResourceMetadata = new ProtectedResourceMetadata
        {
            Resource = oauth.Resource!,
            AuthorizationServers = [authorizationServer],
            ScopesSupported = [oauth.Scope],
            ResourceName = "VeloTime",
            ResourceDocumentation = "https://github.com/asbjorjo/VeloTimer/blob/develop/docs/app-developer-guide.md#ai-assistants-mcp",
        });
    builder.Services.AddHttpClient(ApiTokenExchange.ClientName, client => client.BaseAddress = new Uri(issuer.TrimEnd('/') + "/"));
}
// Exchanged API tokens, one entry each (ApiTokenExchange).
builder.Services.AddMemoryCache(options => options.SizeLimit = 10_000);
if (!builder.Services.Any(d => d.ServiceType == typeof(TimeProvider))) builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ApiTokenExchange>();
builder.Services.AddScoped<CallerApiToken>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(McpServer.Policy, policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => McpCaller.Allowed(context.User, oauth)));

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
    // The public endpoint has no caller: the same 60 a minute and 5 at once, per client address.
    options.AddPolicy(McpServer.PublicRateLimit, context =>
        RateLimitPartition.Get(McpClientAddressLimit.ClientAddress(context), _ => new McpCallerLimiter()));
});

builder.Services.AddVeloTimeApis();
builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "velotime", Title = "VeloTime", Version = McpServer.Version };
        options.ServerInstructions = McpServer.Instructions;
    })
    .WithHttpTransport(options =>
    {
        options.Stateless = true;
        // Stateless: each request gets its own server options, so the public endpoint can drop the rider tools there.
        options.ConfigureSessionOptions = (context, server, _) =>
        {
            if (context.Request.Path.StartsWithSegments(McpServer.PublicPath)) McpServer.RestrictToPublic(server);
            return Task.CompletedTask;
        };
    })
    .WithTools<RiderTools>()
    .WithTools<TrackTools>();

var app = builder.Build();

app.UseMcpClientAddressLimit();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapDefaultEndpoints();
app.MapMcp("/").RequireAuthorization(McpServer.Policy).RequireRateLimiting(McpServer.RateLimit);
// No sign-in: the track tools only (docs/mcp-server-plan.md "Public endpoint").
app.MapMcp(McpServer.PublicPath).AllowAnonymous().RequireRateLimiting(McpServer.PublicRateLimit);

app.Run();

public partial class Program;
