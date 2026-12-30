using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.Module.Access.Service;
using VeloTime.Module.Access.Storage;

namespace VeloTime.Module.Access;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddModuleAccess(this IHostApplicationBuilder builder)
    {
        builder.AddModuleStorage<AccessDbContext>(connectionName: "velotimedb");
        builder.Services.AddSingleton(TimeProvider.System);
        // Snapshots live in the shared module cache; writes evict them for every service (docs/guides/caching.md).
        builder.AddModuleCache();
        builder.Services.AddScoped<AccessService>();
        builder.Services.AddScoped<PersonalTokenService>();
        builder.Services.AddScoped<RidingTeamService>();
        return builder;
    }
}
