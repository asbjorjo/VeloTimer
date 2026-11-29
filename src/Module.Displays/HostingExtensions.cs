using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.Module.Displays.Service;
using VeloTime.Module.Displays.Storage;

namespace VeloTime.Module.Displays;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddModuleDisplays(this IHostApplicationBuilder builder)
    {
        builder.AddModuleStorage<DisplaysDbContext>(connectionName: "velotimedb");
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<DisplayService>();
        builder.Services.AddScoped<DisplayAssetService>();
        return builder;
    }
}
