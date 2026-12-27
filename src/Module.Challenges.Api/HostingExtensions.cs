using Duende.AccessTokenManagement;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Challenges.Api;

public static class HostingExtensions
{
    /// <summary>The Keycloak client Challenges reads Statistics and sends notices with.</summary>
    public const string ClientName = "velotime.challenges.api";

    public static IHostApplicationBuilder AddChallengesApi(this IHostApplicationBuilder builder)
    {
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o => o.UseModuleConventions(problemCode: true));

        builder.AddModuleCache();
        // Build-time OpenAPI generation has no Keycloak secret; a running host without one stops here.
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider") builder.AddModuleIdentity(ClientName);
        builder.Services.AddStatisticsClient().AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse(ClientName));
        builder.Services.AddNotificationsClient().AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse(ClientName));
        // Facilities' reads are anonymous.
        builder.Services.AddFacilitiesClient();
        builder.Services.AddFacilityVisibility();
        builder.Services.AddScoped<IChallengeFacilitySource, FacilitiesChallengeFacilitySource>();
        builder.Services.AddScoped<IChallengeScoreSource, StatisticsChallengeScoreSource>();
        builder.Services.AddScoped<ITrophyNoticeSender, NotificationsTrophyNoticeSender>();
        return builder;
    }
}
