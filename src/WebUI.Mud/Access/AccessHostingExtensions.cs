using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Access;

file static class ServiceCollectionRemoval
{
    public static void RemoveAll<T>(this IServiceCollection services)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(T)).ToList()) services.Remove(descriptor);
    }
}

public static class AccessHostingExtensions
{
    /// <summary>
    /// The Access client with the user's token, the snapshot source that uses the stored token, the claims that carry
    /// the snapshot to WebAssembly, and the shared admin service. Call after <c>AddAdministrationAuthorization</c>.
    /// </summary>
    public static void AddWebUiAccess(this WebApplicationBuilder builder)
    {
        builder.Services.AddAccessClient().AddDefaultAccessTokenResiliency().AddSignedInUserAccessTokenHandler();
        // Replaces the bearer-forwarding source AddAdministrationAuthorization registered.
        builder.Services.RemoveAll<IAccessSnapshotSource>();
        builder.Services.AddScoped<IAccessSnapshotSource, WebUiAccessSnapshotSource>();
        builder.Services.AddTransient<IClaimsTransformation, AccessClaimsTransformation>();
        builder.Services.AddScoped<IAccessAdministrationService, ServerAccessAdministrationService>();
        builder.Services.AddScoped<IRidingTeamsService, ServerRidingTeamsService>();
    }
}
