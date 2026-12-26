using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using VeloTime.Module.Export.Service;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Export.Strava;

namespace VeloTime.Module.Export;

public static class HostingExtensions
{
    public const string DataProtectionApplication = "VeloTime.Export";

    /// <summary>
    /// The Export service: storage, the Data Protection key ring in the <c>export</c> schema (tokens stay readable
    /// across restarts and replicas), the Strava client and the upload worker.
    /// </summary>
    public static IHostApplicationBuilder AddModuleExport(this IHostApplicationBuilder builder)
    {
        builder.AddModuleStorage<ExportDbContext>(connectionName: "velotimedb");
        builder.Services.AddSingleton(TimeProvider.System);
        // Build-time OpenAPI generation starts the host without a database: no key ring and no worker there.
        var openApiGeneration = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
        var dataProtection = builder.Services.AddDataProtection().SetApplicationName(DataProtectionApplication);
        if (!openApiGeneration)
        {
            dataProtection.PersistKeysToDbContext<ExportDbContext>();
            // The ring sits next to the tokens it protects: encrypt it with a key kept outside the database (read when the
            // ring is first used, so test hosts can supply it late). Required outside Development.
            builder.Services.AddSingleton<KeyRingKeySource>();
            builder.Services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
                .Configure<KeyRingKeySource>((o, source) => { if (source.Key is { } key) o.XmlEncryptor = new KeyRingXmlEncryptor(key); });
        }
        builder.Services.AddOptions<StravaOptions>().BindConfiguration(StravaOptions.Section);
        builder.Services.AddSingleton<StravaRateLimit>();
        // No handler retries at all: every Strava response must reach StravaRateLimit (a retried 429 would hide it),
        // and the worker retries with backoff; Strava answers duplicate uploads.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers replaces the service defaults' retrying handler.
        builder.Services.AddHttpClient<StravaClient>()
            .RemoveAllResilienceHandlers()
            .AddStandardResilienceHandler(o => o.Retry.ShouldHandle = _ => ValueTask.FromResult(false));
#pragma warning restore EXTEXP0001
        builder.Services.AddScoped<ExportConnectionService>();
        builder.Services.AddScoped<ExportJobService>();
        builder.Services.AddScoped<ExportLapPointService>();
        builder.Services.AddScoped<StravaWebhookService>();
        builder.Services.AddOptions<AutoExportOptions>().BindConfiguration(AutoExportOptions.Section);
        if (!openApiGeneration)
        {
            builder.Services.AddHostedService<ExportUploadWorker>();
            builder.Services.AddHostedService<StravaSubscriptionWorker>();
        }
        return builder;
    }

    /// <summary>
    /// Auto-export (docs/session-export-plan.md, phase 3): the worker that looks at closed sessions. The host supplies the
    /// <see cref="IExportSessionSource"/> and the <c>RidingSessionChangedV1</c> consumer, and marks the feature available.
    /// </summary>
    public static IHostApplicationBuilder AddModuleExportAutoExport(this IHostApplicationBuilder builder)
    {
        builder.Services.PostConfigure<AutoExportOptions>(o => o.Available = true);
        builder.Services.AddScoped<RidingSessionChangedHandler>();
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
            builder.Services.AddHostedService<AutoExportWorker>();
        return builder;
    }
}
