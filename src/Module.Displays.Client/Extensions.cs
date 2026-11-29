using VeloTime.Module.Displays.Client;

namespace Microsoft.Extensions.DependencyInjection;

public static class Extensions
{
    public static IHttpClientBuilder AddDisplaysClient(this IServiceCollection services) =>
        services.AddHttpClient<IDisplaysClient, DisplaysClient>(
            static client => client.BaseAddress = new("https+http://module-displays-api"));
}
