using System.Net.Http.Headers;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Conditions.Client;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Client;

namespace VeloTime.Mcp;

/// <summary>
/// The domain API clients the tools call (docs/mcp-server-plan.md "Why a separate service"). Rider reads go to
/// Statistics with the caller's own personal access token, so Statistics applies its access rules as for any other
/// client; public reads go without a token, because the public routes do not accept personal tokens. The server has
/// no Export client: nothing from Strava is ever reachable from here.
/// </summary>
public sealed class VeloTimeApis(IHttpClientFactory clients)
{
    public const string StatisticsRider = "statistics-rider";
    public const string StatisticsPublic = "statistics-public";
    public const string Facilities = "facilities-public";
    public const string Conditions = "conditions-public";

    /// <summary>Statistics with the caller's token: the rider's and coached riders' reads.</summary>
    public IStatisticsClient Rider => new StatisticsClient(clients.CreateClient(StatisticsRider));

    /// <summary>Statistics without a token: leaderboards, latest results, Hall of Fame, activity.</summary>
    public IStatisticsClient Public => new StatisticsClient(clients.CreateClient(StatisticsPublic));

    public IFacilitiesClient FacilitiesPublic => new FacilitiesClient(clients.CreateClient(Facilities));

    public IConditionsClient ConditionsPublic => new ConditionsClient(clients.CreateClient(Conditions));
}

public static class VeloTimeApisRegistration
{
    public static IServiceCollection AddVeloTimeApis(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddTransient<CallerTokenHandler>();
        services.AddHttpClient(VeloTimeApis.StatisticsRider, static client => client.BaseAddress = new("https+http://module-statistics-api"))
            .AddHttpMessageHandler<CallerTokenHandler>();
        services.AddHttpClient(VeloTimeApis.StatisticsPublic, static client => client.BaseAddress = new("https+http://module-statistics-api"));
        services.AddHttpClient(VeloTimeApis.Facilities, static client => client.BaseAddress = new("https+http://module-facilities-api"));
        services.AddHttpClient(VeloTimeApis.Conditions, static client => client.BaseAddress = new("https+http://module-conditions-api"));
        services.AddScoped<VeloTimeApis>();
        return services;
    }
}

/// <summary>
/// Sends the rider reads with the caller's personal access token, or with the API token exchanged for the caller's
/// Keycloak token (<see cref="CallerApiToken"/>); never with the caller's Keycloak token itself.
/// </summary>
public sealed class CallerTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext?.RequestServices.GetService<CallerApiToken>() is { } caller &&
            await caller.GetAsync(cancellationToken) is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
