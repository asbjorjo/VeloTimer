using System.Net.Http.Headers;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using VeloTime.Module.Conditions.Met;
using VeloTime.Module.Conditions.Sensors;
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
        builder.Services.AddScoped<FacilityConditionsHistory>();
        builder.Services.AddScoped<SensorReadingStore>();
        builder.Services.AddScoped<SensorRollup>();
        builder.Services.AddOptions<MetForecastOptions>().BindConfiguration(MetForecastOptions.Section);
        builder.Services.AddMetForecastClient();
        builder.Services.AddScoped<MetForecastFetcher>();
        builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(ConditionsInstrumentation.Name));
        return builder;
    }

    /// <summary>
    /// The MET Locationforecast client: identifying User-Agent with the configured contact, and no automatic retries.
    /// The service defaults add a standard resilience handler to every client, which would retry a 429 or 5xx within
    /// seconds; MET asks clients to back off instead, and <see cref="MetForecastFetcher"/> schedules its own retries
    /// (Retry-After, RetryAfterFailure).
    /// </summary>
    public static IHttpClientBuilder AddMetForecastClient(this IServiceCollection services)
    {
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is experimental, but the only way to drop the default handler from one client.
        return services.AddHttpClient<MetForecastClient>(MetForecastClient.HttpClientName, (services, client) =>
        {
            client.BaseAddress = MetForecastClient.BaseAddress;
            client.Timeout = TimeSpan.FromSeconds(30);
            // MET's terms: identify the application and give a contact (https://docs.api.met.no/doc/TermsOfService).
            var version = typeof(HostingExtensions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion.Split('+')[0] ?? "1.0";
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VeloTime", version));
            if (services.GetRequiredService<IOptions<MetForecastOptions>>().Value.Contact is { Length: > 0 } contact)
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue($"({contact.Trim()})"));
        }).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
    }
}
