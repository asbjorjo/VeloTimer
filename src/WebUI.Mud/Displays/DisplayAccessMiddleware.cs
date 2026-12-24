using VeloTime.Module.Displays.Interface;
using VeloTime.WebUI.Mud.Endpoints;

namespace VeloTime.WebUI.Mud.Displays;

/// <summary>Marks a screen route whose <c>{slug}</c> is checked against the facility's access rule.</summary>
internal sealed class DisplayAccessMetadata
{
    internal static readonly DisplayAccessMetadata Instance = new();
}

/// <summary>
/// Refuses info screen requests from viewers without an allowed address or the secret link. It must run before the
/// output cache, which gives every viewer the same stored response, and after the forwarded headers, which hold the
/// viewer's address.
/// </summary>
internal static class DisplayAccessMiddleware
{
    internal static IApplicationBuilder UseDisplayAccess(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<DisplayAccessMetadata>() is null || http.GetRouteValue("slug") is not string slug)
        {
            await next(http);
            return;
        }
        IResult? refusal = null;
        try
        {
            // No rule covers a slug that cannot exist, so it must not get as far as the cache.
            if (!DisplayRules.IsValidSlug(slug))
            {
                await (await DisplayScreenEndpoints.NotFound(http, slug)).ExecuteAsync(http);
                return;
            }
            var rule = await http.RequestServices.GetRequiredService<DisplayAccessRules>().GetAsync(slug, http.RequestAborted);
            if (rule is not null && !DisplayAccessRules.Allows(rule, http.Connection.RemoteIpAddress, http.Request.Query[DisplayNetworks.KeyParameter]))
                refusal = await DisplayScreenEndpoints.Restricted(http, slug);
        }
        catch (Exception e) when (!http.RequestAborted.IsCancellationRequested)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DisplayAccessMiddleware))
                .LogWarning(e, "Reading who may open screen {Slug} failed and no earlier rule is known; answering unavailable.", slug);
            refusal = await DisplayScreenEndpoints.Unavailable(http, slug);
        }
        if (refusal is null) await next(http);
        else await refusal.ExecuteAsync(http);
    });
}
