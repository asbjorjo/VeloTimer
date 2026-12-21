using VeloTime.Module.Conditions.Client;

namespace Microsoft.Extensions.DependencyInjection;

public static class Extensions
{
    public static IHttpClientBuilder AddConditionsClient(this IServiceCollection services) =>
        services.AddHttpClient<IConditionsClient, ConditionsClient>(
            static client => client.BaseAddress = new("https+http://module-conditions-api"));
}
