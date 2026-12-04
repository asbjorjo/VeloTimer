using VeloTime.Module.Facilities.Client;

namespace Microsoft.Extensions.DependencyInjection;

public static class Extensions
{
    public static IHttpClientBuilder AddFacilitiesClient(this IServiceCollection services)
    {
        var httpBuilder = services.AddHttpClient<IFacilitiesClient, FacilitiesClient>(
            static client => client.BaseAddress = new("https+http://module-facilities-api"));
        return httpBuilder;
    }

    /// <summary>
    /// Registers <see cref="VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility"/> over the Facilities client.
    /// Needs <c>AddFacilitiesClient</c> and a HybridCache (<c>AddModuleCache</c>) sharing Redis with Facilities.
    /// </summary>
    public static IServiceCollection AddFacilityVisibility(this IServiceCollection services)
    {
        if (!System.Linq.Enumerable.Any(services, service => service.ServiceType == typeof(FacilityVisibilityLastKnown)))
            services.AddSingleton<FacilityVisibilityLastKnown>();
        services.AddTransient<VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility, FacilityVisibility>();
        return services;
    }
}
