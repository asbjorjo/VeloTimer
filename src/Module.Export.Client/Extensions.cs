using VeloTime.Module.Export.Client;

namespace Microsoft.Extensions.DependencyInjection;

public static class Extensions
{
    public static IHttpClientBuilder AddExportClient(this IServiceCollection services) =>
        services.AddHttpClient<IExportClient, ExportClient>(
            static client => client.BaseAddress = new("https+http://module-export-api"));
}
