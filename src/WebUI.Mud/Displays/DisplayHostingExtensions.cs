using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Displays;

public static class DisplayHostingExtensions
{
    /// <summary>
    /// The Displays client with the user's token (admin pages) and the anonymous reader the info screens use; screens
    /// carry no sign-in, so their reads never attach an Authorization header. Admin pages and the admin BFF share
    /// <see cref="ServerDisplaysAdministrationService"/>.
    /// </summary>
    public static void AddWebUiDisplays(this WebApplicationBuilder builder)
    {
        builder.Services.AddDisplaysClient().AddDefaultAccessTokenResiliency().AddUserAccessTokenHandler();
        builder.Services.AddHttpClient(DisplayContentReader.ClientName,
            static client => client.BaseAddress = new("https+http://module-displays-api"));
        builder.Services.AddScoped<DisplayContentReader>();
        builder.Services.AddScoped<IDisplaysAdministrationService, ServerDisplaysAdministrationService>();
    }
}
