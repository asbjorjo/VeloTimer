using VeloTime.Module.Access.Client;

namespace Microsoft.Extensions.DependencyInjection;

public static class Extensions
{
    public static IHttpClientBuilder AddAccessClient(this IServiceCollection services) =>
        services.AddHttpClient<IAccessClient, AccessClient>(
            static client => client.BaseAddress = new("https+http://module-access-api"));
}
