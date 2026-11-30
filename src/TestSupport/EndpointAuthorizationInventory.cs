using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace VeloTime.TestSupport;

/// <summary>
/// Endpoint inventory for the access-control requirement tests (docs/access-control-plan.md phase 4). Every route
/// must carry authorization metadata that is not overridden by <see cref="IAllowAnonymous"/>, unless it is named in
/// the host's explicit allow-list of public routes; a route with an <c>admin</c> path segment can never be public. A
/// new anonymous route (a write especially) fails the test until someone decides it is public. Linked into the test
/// projects that host an API or the WebUI.
/// </summary>
public static class EndpointAuthorizationInventory
{
    private static readonly HashSet<string> ReadMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS" };

    /// <summary>One routed endpoint per HTTP method (<c>*</c> when it accepts any method).</summary>
    public sealed record Route(string Method, string Pattern, bool Authorized, bool Anonymous, IReadOnlyList<string> Policies)
    {
        public string Key => $"{Method} {Pattern}";
        public bool IsAdmin => Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries).Contains("admin", StringComparer.OrdinalIgnoreCase);
        public bool IsWrite => !ReadMethods.Contains(Method);
        /// <summary>What the authorization middleware enforces: authorize data and no anonymous override.</summary>
        public bool Protected => Authorized && !Anonymous;
    }

    public static IReadOnlyList<Route> Routes(IServiceProvider services)
    {
        var routes = new List<Route>();
        foreach (var endpoint in services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var pattern = "/" + (endpoint.RoutePattern.RawText ?? "").TrimStart('/');
            var authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var authorized = authorizeData.Any() || endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>().Any();
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var policies = authorizeData.Select(data => data.Policy ?? "(authenticated)").Distinct(StringComparer.Ordinal).ToList();
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            foreach (var method in methods is { Count: > 0 } ? methods : ["*"])
                routes.Add(new Route(method.ToUpperInvariant(), pattern, authorized, anonymous, policies));
        }
        return routes.DistinctBy(route => route.Key).OrderBy(route => route.Pattern, StringComparer.Ordinal)
            .ThenBy(route => route.Method, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The problems with a host's routes: any route without enforced authorization that is not allow-listed, any admin
    /// route without it (admin routes can never be allow-listed), and allow-list entries that no longer name an
    /// unprotected route (stale entries must be removed).
    /// </summary>
    /// <param name="staticFilesArePublic">
    /// Treat literal GET or HEAD routes to a file (last segment has an extension and no parameter, as mapped by
    /// <c>MapStaticAssets</c>), and any-method file routes under <c>/_framework/</c>, as public without listing each one. Only the WebUI
    /// serves such files.
    /// </param>
    public static IReadOnlyList<string> Violations(IServiceProvider services, IEnumerable<string> anonymousAllowList,
        bool staticFilesArePublic = false)
    {
        var routes = Routes(services);
        var allowed = anonymousAllowList.ToHashSet(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var route in routes.Where(route => !route.Protected))
        {
            if (route.IsAdmin) problems.Add($"unprotected admin route: {route.Key}");
            else if (staticFilesArePublic && IsStaticFile(route)) continue;
            else if (!allowed.Contains(route.Key))
                problems.Add($"unprotected {(route.IsWrite ? "write" : "read")} route not in the allow-list: {route.Key}");
        }
        var unprotected = routes.Where(route => !route.Protected).Select(route => route.Key).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(allowed.Where(key => !unprotected.Contains(key)).Order(StringComparer.Ordinal)
            .Select(key => $"stale allow-list entry (route missing or now protected): {key}"));
        return problems;
    }

    private static bool IsStaticFile(Route route)
    {
        // Any-method file routes are only the Blazor framework's (resource-collection*.js).
        if (route.Method is not ("GET" or "HEAD") && !(route.Method == "*" && route.Pattern.StartsWith("/_framework/", StringComparison.Ordinal)))
            return false;
        var last = route.Pattern[(route.Pattern.LastIndexOf('/') + 1)..];
        return !last.Contains('{') && Path.HasExtension(last);
    }

    /// <summary>A readable dump of the inventory, for assertion messages.</summary>
    public static string Describe(IServiceProvider services, bool skipStaticFiles = false) => string.Join(Environment.NewLine,
        Routes(services).Where(route => !skipStaticFiles || !IsStaticFile(route)).Select(route =>
            $"{route.Key} -> {(route.Protected ? string.Join(",", route.Policies) : route.Anonymous ? "anonymous" : "none")}"));
}
