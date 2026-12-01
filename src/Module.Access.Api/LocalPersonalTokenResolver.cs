using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Access.Api;

/// <summary>Inside Access a personal token is checked against the database, which also records its use.</summary>
public sealed class LocalPersonalTokenResolver(PersonalTokenService tokens) : IPersonalTokenResolver
{
    public Task<PersonalTokenIdentityDTO?> ResolveAsync(string token, CancellationToken cancellationToken) =>
        tokens.AuthenticateAsync(token, cancellationToken);
}
