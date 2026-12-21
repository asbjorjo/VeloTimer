using System.Diagnostics.CodeAnalysis;

namespace VeloTime.Module.Access.Interface.Data;

/// <summary>
/// A personal access token as its owner sees it in the list; the token itself is shown only once, on creation.
/// <paramref name="Scopes"/> holds <see cref="PersonalTokenScopes"/> values.
/// </summary>
public sealed record PersonalTokenDTO(
    Guid Id,
    string Name,
    IReadOnlyList<string> Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt);

/// <summary>
/// Creates a personal access token for the caller. <paramref name="Name"/> (1 to 64 characters) says what it is for;
/// <paramref name="ExpiresAt"/> optionally ends it; <paramref name="Scopes"/> defaults to <c>live:read</c>.
/// </summary>
public sealed record CreatePersonalTokenRequest(string Name, DateTimeOffset? ExpiresAt = null, IReadOnlyList<string>? Scopes = null);

/// <summary>The created token and its secret value (<c>vt_pat_&lt;id&gt;_&lt;secret&gt;</c>), returned once.</summary>
public sealed record PersonalTokenCreatedDTO(PersonalTokenDTO Token, string Value);

/// <summary>
/// What a personal access token stands for, answered to the token itself on <see cref="AccessRoutes.MyPersonalToken"/>:
/// services resolve a presented token through it.
/// </summary>
public sealed record PersonalTokenIdentityDTO(Guid TokenId, Guid UserId, IReadOnlyList<string> Scopes, DateTimeOffset? ExpiresAt);

public static class PersonalTokenScopes
{
    /// <summary>The live stream and live session reads: the owner's own data and riders who granted them <c>rider.view</c>.</summary>
    public const string LiveRead = "live:read";

    /// <summary>
    /// The VeloTime MCP server's reads (docs/mcp-server-plan.md): the owner's sessions, results, personal bests and
    /// conditions, the same for riders who granted them <c>rider.view</c>, and the live session.
    /// </summary>
    public const string McpRead = "mcp:read";

    public static IReadOnlyList<string> All { get; } = [LiveRead, McpRead];
}

public static class PersonalTokenLimits
{
    public const int NameMaxLength = 64;
    /// <summary>Live (not revoked, not expired) tokens one account may hold.</summary>
    public const int MaxActivePerUser = 10;
}

/// <summary>The <c>vt_pat_&lt;id&gt;_&lt;secret&gt;</c> format: the id is the token's 32 hex digits, the secret base64url.</summary>
public static class PersonalTokenFormat
{
    public const string Prefix = "vt_pat_";
    private const int IdLength = 32;
    private const int MaxSecretLength = 128;

    public static string Format(Guid id, string secret) => $"{Prefix}{id:N}_{secret}";

    public static bool LooksLikeToken([NotNullWhen(true)] string? value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static bool TryParse(string? value, out Guid id, [NotNullWhen(true)] out string? secret)
    {
        id = Guid.Empty;
        secret = null;
        if (!LooksLikeToken(value) || value.Length < Prefix.Length + IdLength + 2 || value.Length > Prefix.Length + IdLength + 1 + MaxSecretLength)
            return false;
        if (value[Prefix.Length + IdLength] != '_' ||
            !Guid.TryParseExact(value.AsSpan(Prefix.Length, IdLength), "N", out id) || id == Guid.Empty)
            return false;
        var rest = value[(Prefix.Length + IdLength + 1)..];
        if (!rest.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        secret = rest;
        return true;
    }
}
