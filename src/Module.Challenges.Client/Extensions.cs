using VeloTime.Module.Challenges.Client;

namespace Microsoft.Extensions.DependencyInjection;

public static class Extensions
{
    public static IHttpClientBuilder AddChallengesClient(this IServiceCollection services) =>
        services.AddHttpClient<IChallengesClient, ChallengesClient>(
            static client => client.BaseAddress = new("https+http://module-challenges-api"));
}
