using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.Module.Common;

/// <summary>
/// Tokens the MCP server got by token exchange for a signed-in assistant (docs/mcp-server-plan.md "Calling the APIs")
/// carry the rider's subject but act for an AI assistant, so they reach exactly what an mcp:read personal access token
/// reaches: endpoints marked <c>AllowPersonalToken(mcp:read)</c> (or any token). Everywhere else they are refused, so a
/// fault in the MCP server cannot write rider data, manage tokens or grants, or do admin work.
/// </summary>
public static class McpDelegatedTokens
{
    /// <summary>The Keycloak client that exchanges the assistants' tokens (its tokens' azp).</summary>
    public const string ExchangeClientId = "velotime.mcp.server";

    public static bool IsDelegated(ClaimsPrincipal? user) =>
        user?.FindFirst("azp")?.Value == ExchangeClientId;

    public static bool Allowed(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetOrderedMetadata<PersonalTokenScopeMetadata>()
            .Any(m => m.Scope is null || m.Scope == PersonalTokenScopes.McpRead) == true;

    /// <summary>Fails a delegated token on an endpoint that does not allow mcp:read.</summary>
    public static void Restrict(JwtBearerOptions options)
    {
        options.Events ??= new JwtBearerEvents();
        var validated = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = async context =>
        {
            await validated(context);
            if (context.Result is null && IsDelegated(context.Principal) && !Allowed(context.HttpContext))
                context.Fail("Tokens exchanged for AI assistants only reach the reads that allow mcp:read.");
        };
    }
}
