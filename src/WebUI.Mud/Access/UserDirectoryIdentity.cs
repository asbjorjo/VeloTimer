using Duende.AccessTokenManagement;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>
/// The frontend's Keycloak service account (client <c>velotime.webui.directory</c>, realm role
/// <c>velotime-user-directory</c>: realm-management view-users and query-users). It reads the user directory for owner
/// names and grant-by-email; who may trigger a lookup is decided by <c>AccessPolicies</c> in the BFF, not by Keycloak.
/// </summary>
internal static class UserDirectoryIdentity
{
    internal const string ClientId = "velotime.webui.directory";

    internal static readonly ClientCredentialsClientName ClientName = ClientCredentialsClientName.Parse(ClientId);

    /// <summary>The secret comes from <c>USER_DIRECTORY_CLIENT_SECRET</c>; without it lookups fail with 503, sign-in still works.</summary>
    internal static IHostApplicationBuilder AddUserDirectoryIdentity(this IHostApplicationBuilder builder)
    {
        var authority = builder.Configuration.GetConnectionString("keycloak")
            ?? (builder.Environment.IsDevelopment() ? "https+http://keycloak/realms/velotime" : "https://keycloak.invalid/realms/velotime");
        var secret = builder.Configuration["USER_DIRECTORY_CLIENT_SECRET"];
        builder.Services.AddClientCredentialsTokenManagement()
            .AddClient(ClientName, options =>
            {
                options.TokenEndpoint = new Uri($"{authority.TrimEnd('/')}/protocol/openid-connect/token");
                options.ClientId = Duende.AccessTokenManagement.ClientId.Parse(ClientId);
                if (!string.IsNullOrWhiteSpace(secret)) options.ClientSecret = ClientSecret.Parse(secret);
            });
        return builder;
    }
}
