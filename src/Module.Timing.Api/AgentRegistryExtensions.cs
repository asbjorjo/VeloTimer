using VeloTime.Module.Common.Azure;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api;

internal static class AgentRegistryExtensions
{
    public const string HttpClientName = "agent-registry";

    /// <summary>
    /// Registers <see cref="AgentRegistryAccessService"/>. It reaches Azure only when both <c>AgentRegistry</c> and
    /// <c>AzureIdentity</c> are configured; otherwise it reports the feature as not configured.
    /// </summary>
    public static IHostApplicationBuilder AddAgentRegistryAccess(this IHostApplicationBuilder builder)
    {
        var settings = AgentRegistrySettings.From(builder.Configuration);
        var credential = settings is null ? null : AzureFederatedIdentity.CreateCredential(builder.Configuration);
        if (settings is not null && credential is not null)
        {
            builder.Services.AddSingleton(settings);
            builder.Services.AddHttpClient(HttpClientName);
            builder.Services.AddSingleton<IAgentRegistryClient>(services => new AzureContainerRegistryClient(
                services.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName), credential, settings,
                services.GetService<TimeProvider>()));
        }

        builder.Services.AddScoped(services => new AgentRegistryAccessService(
            services.GetRequiredService<VeloTime.Module.Timing.Storage.TimingDbContext>(),
            services.GetService<IAgentRegistryClient>(), services.GetService<AgentRegistrySettings>(), services.GetService<TimeProvider>()));
        return builder;
    }
}
