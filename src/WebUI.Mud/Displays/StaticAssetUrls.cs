using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;

namespace VeloTime.WebUI.Mud.Displays;

/// <summary>
/// Fingerprinted static asset URLs for pages rendered outside the Razor component endpoints (the info screens, rendered
/// with <see cref="Microsoft.AspNetCore.Components.Web.HtmlRenderer"/>, which has no <c>@Assets</c>). MapStaticAssets
/// serves a fingerprinted URL (<c>velotime.{hash}.css</c>) as <c>immutable</c> for a year, and the plain URL as
/// <c>no-cache</c>, so a kiosk that reloads its page every few seconds would otherwise revalidate every stylesheet.
/// The collection is the one <c>MapRazorComponents</c> attaches to its page endpoints; without one (test hosts,
/// development builds without fingerprints) the plain path is returned.
/// </summary>
internal static class StaticAssetUrls
{
    private static readonly ConditionalWeakTable<EndpointDataSource, ResourceAssetCollection> Collections = new();

    /// <summary>The URL for <paramref name="path"/> (relative to the web root, no leading slash), always root-relative.</summary>
    internal static string Url(IServiceProvider services, string path)
    {
        var assets = Find(services);
        return "/" + (assets is null ? path : assets[path]).TrimStart('/');
    }

    private static ResourceAssetCollection? Find(IServiceProvider services)
    {
        if (services.GetService<EndpointDataSource>() is not { } source) return null;
        if (Collections.TryGetValue(source, out var cached)) return cached;
        var found = source.Endpoints.Select(endpoint => endpoint.Metadata.GetMetadata<ResourceAssetCollection>())
            .FirstOrDefault(collection => collection is not null);
        if (found is not null) Collections.AddOrUpdate(source, found);
        return found;
    }
}
