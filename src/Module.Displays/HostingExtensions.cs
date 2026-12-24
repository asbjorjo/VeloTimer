using VeloTime.Module.Conditions.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.Module.Displays.Content;
using VeloTime.Module.Displays.Service;
using VeloTime.Module.Displays.Storage;

namespace VeloTime.Module.Displays;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddModuleDisplays(this IHostApplicationBuilder builder)
    {
        builder.AddModuleStorage<DisplaysDbContext>(connectionName: "velotimedb");
        builder.Services.AddSingleton(TimeProvider.System);
        // Composed panels share one Statistics read across screens and replicas (README "Backend cache consistency").
        builder.AddModuleCache();
        // Anonymous Statistics and Facilities reads: no access token, the service defaults' resilience and discovery.
        builder.Services.AddStatisticsClient();
        builder.Services.AddFacilitiesClient();
        // Anonymous Notifications reads: the facility's notices for everyone, shown on screens.
        builder.Services.AddNotificationsClient();
        // Anonymous Conditions reads: the facility's conditions now, for the conditions panel.
        builder.Services.AddConditionsClient();
        // Facility subscriptions: screens show content only while Info screens (and Website) are in effect.
        builder.Services.AddFacilityVisibility();
        builder.Services.AddScoped<DisplayContentComposer>();
        builder.Services.AddSingleton<DisplayLastSeen>();
        builder.Services.AddScoped<DisplayService>();
        builder.Services.AddScoped<DisplayAssetService>();
        builder.Services.AddScoped<FacilityScreenAccessService>();
        return builder;
    }
}
