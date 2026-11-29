using System.Security.Claims;
using System.Text.Json;
using VeloTime.Module.Notifications.Service;

namespace VeloTime.Module.Notifications.Api.Identity;

/// <summary>Builds the reader from the validated Keycloak token. Null means anonymous.</summary>
public static class NotificationReaderAccessor
{
    public static NotificationReader? Reader(this ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        var issuer = user.FindFirst("iss")?.Value;
        var subject = user.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject)) return null;
        return new(issuer, subject, Roles(user));
    }

    private static string[] Roles(ClaimsPrincipal user)
    {
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var claim in user.Claims.Where(c => c.Type is "role" or "roles" || c.Type == ClaimTypes.Role))
            roles.Add(claim.Value);
        foreach (var claim in user.FindAll("realm_access")) AddRoles(claim.Value, roles, perClient: false);
        foreach (var claim in user.FindAll("resource_access")) AddRoles(claim.Value, roles, perClient: true);
        roles.RemoveWhere(string.IsNullOrWhiteSpace);
        return roles.ToArray();
    }

    private static void AddRoles(string json, HashSet<string> roles, bool perClient)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (perClient)
                foreach (var client in document.RootElement.EnumerateObject()) Add(client.Value, roles);
            else Add(document.RootElement, roles);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A malformed role claim grants no roles; it never blocks reading public notices.
        }
    }

    private static void Add(JsonElement element, HashSet<string> roles)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("roles", out var values)
            || values.ValueKind != JsonValueKind.Array) return;
        foreach (var value in values.EnumerateArray())
            if (value.ValueKind == JsonValueKind.String) roles.Add(value.GetString()!);
    }
}
