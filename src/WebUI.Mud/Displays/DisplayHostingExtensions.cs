using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Polly;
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
        builder.Services.AddDisplaysClient().AddDefaultAccessTokenResiliency().AddSignedInUserAccessTokenHandler();
        // Screens poll on their own schedule and back off, so this client does not retry: the defaults' standard
        // handler (retries, 30 s) would multiply upstream load during an outage and outlast the kiosk's 10 s timeout.
#pragma warning disable EXTEXP0001 // The supported way to drop the handler ConfigureHttpClientDefaults adds.
        builder.Services.AddHttpClient(DisplayContentReader.ClientName,
                static client => client.BaseAddress = new("https+http://module-displays-api"))
            .RemoveAllResilienceHandlers()
            .AddResilienceHandler(DisplayContentReader.ClientName,
                static pipeline => pipeline.AddTimeout(DisplayContentReader.RequestTimeout));
#pragma warning restore EXTEXP0001
        builder.Services.AddScoped<DisplayContentReader>();
        builder.Services.AddSingleton(services => new DisplayAccessRules(services.GetRequiredService<IHttpClientFactory>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System));
        builder.Services.AddSingleton(services =>
            new DisplayLastGoodContent(services.GetService<TimeProvider>() ?? TimeProvider.System));
        builder.Services.AddScoped<IDisplaysAdministrationService, ServerDisplaysAdministrationService>();
    }
}
