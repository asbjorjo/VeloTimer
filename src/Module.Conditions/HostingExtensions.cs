using System.Net.Http.Headers;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using VeloTime.Module.Conditions.Met;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddModuleConditions(this IHostApplicationBuilder builder)
    {
        builder.AddModuleStorage<ConditionsDbContext>(connectionName: "velotimedb");
        builder.Services.AddSingleton(TimeProvider.System);
        // Facility settings are shared across replicas for a minute (README "Backend cache consistency").
        builder.AddModuleCache();
        // Anonymous Facilities reads: every facility's location, elevation and environment.
        builder.Services.AddFacilitiesClient();
        builder.Services.AddFacilityVisibility();
        builder.Services.AddScoped<ConditionsFacilities>();
        builder.Services.AddScoped<FacilityConditionsReader>();
        builder.Services.AddOptions<MetForecastOptions>().BindConfiguration(MetForecastOptions.Section);
        builder.Services.AddHttpClient<MetForecastClient>(MetForecastClient.HttpClientName, (services, client) =>
        {
            client.BaseAddress = MetForecastClient.BaseAddress;
            client.Timeout = TimeSpan.FromSeconds(30);
            // MET's terms: identify the application and give a contact (https://docs.api.met.no/doc/TermsOfService).
            var version = typeof(HostingExtensions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion.Split('+')[0] ?? "1.0";
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VeloTime", version));
            if (services.GetRequiredService<IOptions<MetForecastOptions>>().Value.Contact is { Length: > 0 } contact)
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue($"({contact.Trim()})"));
        });
        builder.Services.AddScoped<MetForecastFetcher>();
        builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(ConditionsInstrumentation.Name));
        return builder;
    }
}
