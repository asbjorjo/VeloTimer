using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Model;
using VeloTime.Module.Access.Storage;

namespace VeloTime.Module.Access.Service;

/// <summary>
/// Personal access tokens (docs/live-rider-feed-plan.md "Third-party sign-in", api/access-contract.md "Personal access
/// tokens"): created and revoked by their owner, shown once, stored as a SHA-256 hash of the secret. Revocation evicts
/// the services' cached resolution of the token, so it stops working at once.
/// </summary>
public sealed class PersonalTokenService(AccessDbContext db, HybridCache cache, TimeProvider time)
{
    private const int SecretBytes = 32;
    /// <summary>Last-used times are written at most this often per token.</summary>
    public static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(1);

    private DateTime Now
    {
        get
        {
            var utc = time.GetUtcNow().UtcDateTime;
            return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
        }
    }

    public async Task<IReadOnlyList<PersonalTokenDTO>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var tokens = await db.PersonalTokens.AsNoTracking().Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAt).Take(200).ToListAsync(cancellationToken);
        return tokens.Select(ToDto).ToList();
    }

    public async Task<PersonalTokenCreatedDTO> CreateAsync(Guid userId, CreatePersonalTokenRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is < 1 or > PersonalTokenLimits.NameMaxLength)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, $"The name must be 1 to {PersonalTokenLimits.NameMaxLength} characters.");
        var scopes = (request.Scopes is { Count: > 0 } requested ? requested : [PersonalTokenScopes.LiveRead])
            .Select(s => s?.Trim() ?? "").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (scopes.Any(s => !PersonalTokenScopes.All.Contains(s)))
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, $"Unknown scope; tokens may carry {string.Join(", ", PersonalTokenScopes.All)}.");
        var now = Now;
        DateTime? expires = request.ExpiresAt is { } end
            ? new DateTime(end.UtcDateTime.Ticks - end.UtcDateTime.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc)
            : null;
        if (expires <= now) throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "The end date is in the past.");
        var active = await db.PersonalTokens.CountAsync(t => t.UserId == userId && t.RevokedAt == null && (t.ExpiresAt == null || t.ExpiresAt > now),
            cancellationToken);
        if (active >= PersonalTokenLimits.MaxActivePerUser)
            throw new AccessException(AccessProblemCodes.TokenLimit, 409,
                $"An account can hold {PersonalTokenLimits.MaxActivePerUser} live tokens; revoke one first.");

        var secret = Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));
        var token = new PersonalAccessToken
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Name = name,
            SecretHash = Hash(secret),
            Scopes = string.Join(' ', scopes),
            CreatedAt = now,
            ExpiresAt = expires,
        };
        db.PersonalTokens.Add(token);
        await db.SaveChangesAsync(cancellationToken);
        return new PersonalTokenCreatedDTO(ToDto(token), PersonalTokenFormat.Format(token.Id, secret));
    }

    /// <summary>Revokes one of the owner's tokens; 404 for anyone else's. Revoking twice keeps the first time.</summary>
    public async Task<PersonalTokenDTO> RevokeAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken)
    {
        var token = await db.PersonalTokens.FirstOrDefaultAsync(t => t.Id == tokenId && t.UserId == userId, cancellationToken)
                    ?? throw new AccessException(AccessProblemCodes.TokenNotFound, 404, "Token not found.");
        if (token.RevokedAt is null)
        {
            token.RevokedAt = Now;
            await db.SaveChangesAsync(cancellationToken);
        }
        await cache.RemoveAsync(AccessCacheKeys.PersonalToken(token.Id), cancellationToken);
        return ToDto(token);
    }

    /// <summary>
    /// The live token behind a presented <c>vt_pat_</c> value, or null when it is malformed, unknown, revoked or expired.
    /// Records the use (at most once per <see cref="LastUsedResolution"/>).
    /// </summary>
    public async Task<PersonalTokenIdentityDTO?> AuthenticateAsync(string? value, CancellationToken cancellationToken)
    {
        if (!PersonalTokenFormat.TryParse(value, out var id, out var secret)) return null;
        var token = await db.PersonalTokens.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        var now = Now;
        if (token is null || !CryptographicOperations.FixedTimeEquals(token.SecretHash, Hash(secret)) || !token.IsActive(now)) return null;
        if (token.LastUsedAt is not { } last || now - last >= LastUsedResolution)
        {
            // A concurrent writer may win; either time is right to the minute.
            await db.PersonalTokens.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, now), cancellationToken);
        }
        return new PersonalTokenIdentityDTO(token.Id, token.UserId, SplitScopes(token.Scopes), Utc(token.ExpiresAt));
    }

    public static IReadOnlyList<string> SplitScopes(string scopes) => scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static PersonalTokenDTO ToDto(PersonalAccessToken token) =>
        new(token.Id, token.Name, SplitScopes(token.Scopes), Utc(token.CreatedAt), Utc(token.ExpiresAt), Utc(token.LastUsedAt), Utc(token.RevokedAt));

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static DateTimeOffset? Utc(DateTime? value) => value is { } v ? Utc(v) : null;

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
