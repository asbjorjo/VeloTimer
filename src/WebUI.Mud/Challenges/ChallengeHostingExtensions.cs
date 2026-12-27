using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Challenges;

public static class ChallengeHostingExtensions
{
    /// <summary>The Challenges client with the user's token, shared by the pages and the BFF.</summary>
    public static void AddWebUiChallenges(this WebApplicationBuilder builder)
    {
        builder.Services.AddChallengesClient().AddDefaultAccessTokenResiliency().AddSignedInUserAccessTokenHandler();
        builder.Services.AddScoped<IChallengesAdministrationService, ServerChallengesAdministrationService>();
        builder.Services.AddScoped<IChallengesService, ServerChallengesService>();
    }
}
