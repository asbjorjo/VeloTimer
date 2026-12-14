using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;

namespace VeloTime.WebUI.Mud.Client.Maps;

/// <summary>
/// The deployment's basemaps (<see cref="MapBasemaps.Section"/>). The WebUI host reads its own configuration; the
/// WebAssembly renderer asks the host through <c>GET api/maps/basemaps</c>, because the client's own configuration
/// only holds the files shipped with it.
/// </summary>
public interface IMapBasemapService
{
    Task<IReadOnlyList<MapBasemap>> GetBasemapsAsync(CancellationToken cancellationToken = default);
}

/// <summary>Basemaps from the host's configuration.</summary>
public sealed class ConfiguredMapBasemapService(IConfiguration configuration) : IMapBasemapService
{
    private readonly IReadOnlyList<MapBasemap> _basemaps = MapBasemaps.Load(configuration);

    public Task<IReadOnlyList<MapBasemap>> GetBasemapsAsync(CancellationToken cancellationToken = default) => Task.FromResult(_basemaps);
}

/// <summary>Basemaps from the WebUI host, asked once per client; the defaults when the host can't be reached.</summary>
public sealed class MapBasemapHttpService(HttpClient httpClient) : IMapBasemapService
{
    private IReadOnlyList<MapBasemap>? _basemaps;

    public async Task<IReadOnlyList<MapBasemap>> GetBasemapsAsync(CancellationToken cancellationToken = default)
    {
        if (_basemaps is not null) return _basemaps;
        try
        {
            var basemaps = await httpClient.GetFromJsonAsync<List<MapBasemap>>("api/maps/basemaps", cancellationToken);
            return _basemaps = basemaps is { Count: > 0 } ? basemaps : MapBasemaps.Defaults;
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException or NotSupportedException)
        {
            return MapBasemaps.Defaults;
        }
    }
}
