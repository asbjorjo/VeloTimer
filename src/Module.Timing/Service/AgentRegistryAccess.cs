using System.Text.Json;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>Thrown when the agent registry is not configured or Azure refuses or fails a call; the API answers 503.</summary>
public sealed class AgentRegistryUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Settings under <c>AgentRegistry</c> (docs/agent-registry-access-plan.md): the Azure Container Registry that holds the
/// agent images, and the pull-only scope map every installation login uses. Terraform (velotime-infra
/// terraform/agent-registry) creates both and writes the IDs to the vault.
/// </summary>
public sealed record AgentRegistrySettings(string ResourceId, string LoginServer, string ScopeMapName, TimeSpan PasswordLifetime,
    IReadOnlyList<string> Repositories, string TokenPrefix = AgentRegistrySettings.DefaultTokenPrefix)
{
    public const string Section = "AgentRegistry";
    public const string DefaultScopeMap = "agents-pull";
    public const int DefaultPasswordLifetimeDays = 365;
    /// <summary>Login names are the prefix plus the installation ID; environments sharing the registry use different prefixes.</summary>
    public const string DefaultTokenPrefix = "agent-";

    /// <summary>The scope map's ARM ID, which a token names.</summary>
    public string ScopeMapId => $"{ResourceId}/scopeMaps/{ScopeMapName}";

    /// <summary>The settings, or null when <c>AgentRegistry:ResourceId</c> or <c>AgentRegistry:LoginServer</c> is missing.</summary>
    public static AgentRegistrySettings? From(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var resourceId = section["ResourceId"]?.Trim().TrimEnd('/');
        var loginServer = section["LoginServer"]?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(resourceId) || string.IsNullOrEmpty(loginServer)) return null;
        if (!resourceId.StartsWith("/subscriptions/", StringComparison.OrdinalIgnoreCase)
            || !resourceId.Contains("/providers/Microsoft.ContainerRegistry/registries/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{Section}:ResourceId must be the registry's Azure resource ID (/subscriptions/.../providers/Microsoft.ContainerRegistry/registries/<name>).");

        var days = int.TryParse(section["PasswordLifetimeDays"], out var parsed) ? parsed : DefaultPasswordLifetimeDays;
        if (days is < 1 or > 730) throw new InvalidOperationException($"{Section}:PasswordLifetimeDays must be between 1 and 730.");
        var scopeMap = section["ScopeMap"];
        var prefix = string.IsNullOrWhiteSpace(section["TokenPrefix"]) ? DefaultTokenPrefix : section["TokenPrefix"]!.Trim();
        // ACR token names are 5-50 of [A-Za-z0-9-]; the installation ID adds 32.
        if (!System.Text.RegularExpressions.Regex.IsMatch(prefix, "^[a-z][a-z0-9-]{0,16}-$"))
            throw new InvalidOperationException($"{Section}:TokenPrefix must be 2 to 18 lowercase letters, digits and dashes, starting with a letter and ending with a dash.");
        // Repositories as a comma-separated string (one vault value) or a configuration array.
        var repositories = (section["Repositories"] ?? string.Join(',', section.GetSection("Repositories").GetChildren().Select(child => child.Value)))
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return new AgentRegistrySettings(resourceId, loginServer, string.IsNullOrWhiteSpace(scopeMap) ? DefaultScopeMap : scopeMap.Trim(),
            TimeSpan.FromDays(days), repositories, prefix);
    }
}

/// <summary>A registry token as Azure reports it.</summary>
public sealed record AgentRegistryToken(string Id, string Name, string? ScopeMapId, bool Enabled, IReadOnlyList<AgentRegistryTokenPassword> Passwords);

public sealed record AgentRegistryTokenPassword(string Name, DateTime? CreatedAtUtc, DateTime? ExpiresAtUtc, string? Value = null);

/// <summary>The registry token operations the Timing API's Azure identity may perform (a custom role on the registry).</summary>
public interface IAgentRegistryClient
{
    Task<AgentRegistryToken?> GetTokenAsync(string name, CancellationToken cancellationToken);
    /// <summary>Creates or updates the token on the scope map, enabled, and waits until Azure has provisioned it.</summary>
    Task<AgentRegistryToken> PutTokenAsync(string name, string scopeMapId, CancellationToken cancellationToken);
    /// <summary>Generates a new value for one password slot (<c>password1</c> or <c>password2</c>) of the token.</summary>
    Task<AgentRegistryTokenPassword> GeneratePasswordAsync(string tokenId, string passwordName, DateTime expiresAtUtc, CancellationToken cancellationToken);
    /// <summary>Deletes the token; a missing token is not an error.</summary>
    Task DeleteTokenAsync(string name, CancellationToken cancellationToken);
}

/// <summary>
/// Pull-only registry logins for installation agents (docs/agent-registry-access-plan.md): one Azure Container Registry
/// token per installation on the shared pull-only scope map. Azure holds the state, so nothing is stored here.
/// </summary>
public sealed class AgentRegistryAccessService(TimingDbContext storage, IAgentRegistryClient? client = null,
    AgentRegistrySettings? settings = null, TimeProvider? timeProvider = null)
{
    private static readonly string[] Slots = ["password1", "password2"];
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public bool IsConfigured => client is not null && settings is not null;

    /// <summary>
    /// The token name for an installation: the environment's prefix and the installation ID, so it is stable when the
    /// agent ID is edited and the environments sharing the registry never collide.
    /// </summary>
    public string TokenName(Guid installationId) => TokenName(settings?.TokenPrefix ?? AgentRegistrySettings.DefaultTokenPrefix, installationId);

    public static string TokenName(string prefix, Guid installationId) => $"{prefix}{installationId:N}";

    public async Task<AgentRegistryAccessDTO> GetAsync(Guid installationId, CancellationToken cancellationToken)
    {
        await RequireInstallationAsync(installationId, cancellationToken);
        if (client is null || settings is null) return new AgentRegistryAccessDTO { Configured = false };
        var token = await CallAsync(() => client.GetTokenAsync(TokenName(installationId), cancellationToken), cancellationToken);
        return new AgentRegistryAccessDTO
        {
            Configured = true,
            LoginServer = settings.LoginServer,
            Username = TokenName(installationId),
            Issued = token is { Enabled: true },
            Passwords = token is { Enabled: true }
                ? token.Passwords.OrderBy(password => password.Name)
                    .Select(password => new AgentRegistryPasswordInfoDTO { Name = password.Name, CreatedAtUtc = password.CreatedAtUtc, ExpiresAtUtc = password.ExpiresAtUtc })
                    .ToList()
                : [],
            Images = settings.Repositories.Select(repository => $"{settings.LoginServer}/{repository}").ToList(),
        };
    }

    /// <summary>
    /// Creates the installation's login if needed and generates a password. A login with two passwords replaces the one
    /// that expires first, so the newer one keeps working while the operator switches. Runs under the installation's
    /// lock, so two requests never pick the same slot and a deleted installation gets no new login.
    /// </summary>
    public async Task<AgentRegistryPasswordDTO> IssuePasswordAsync(Guid installationId, CancellationToken cancellationToken)
    {
        var (registry, configured) = Require();
        await using var registryLock = await LockAsync(installationId, cancellationToken);
        await RequireInstallationAsync(installationId, cancellationToken);
        var name = TokenName(installationId);
        var token = await CallAsync(() => registry.GetTokenAsync(name, cancellationToken), cancellationToken);
        // A token on another scope map (edited by hand) or a disabled one is put back on the pull-only map.
        if (token is null || !token.Enabled || !string.Equals(token.ScopeMapId, configured.ScopeMapId, StringComparison.OrdinalIgnoreCase))
            token = await CallAsync(() => registry.PutTokenAsync(name, configured.ScopeMapId, cancellationToken), cancellationToken);

        var slot = NextSlot(token.Passwords);
        // Azure keeps whole seconds; trimming keeps the returned expiry equal to what the list shows later.
        var now = _time.GetUtcNow().UtcDateTime;
        var expires = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)).Add(configured.PasswordLifetime);
        var password = await CallAsync(() => registry.GeneratePasswordAsync(token.Id, slot, expires, cancellationToken), cancellationToken);
        if (string.IsNullOrEmpty(password.Value))
            throw new AgentRegistryUnavailableException("The registry returned no password.");
        return new AgentRegistryPasswordDTO
        {
            LoginServer = configured.LoginServer,
            Username = name,
            Password = password.Value,
            ExpiresAtUtc = password.ExpiresAtUtc ?? expires,
            PasswordName = slot,
        };
    }

    /// <summary>Deletes the installation's login: every password stops working at once.</summary>
    public async Task RevokeAsync(Guid installationId, CancellationToken cancellationToken)
    {
        var (registry, _) = Require();
        await using var registryLock = await LockAsync(installationId, cancellationToken);
        await RequireInstallationAsync(installationId, cancellationToken);
        await DeleteTokenAsync(registry, installationId, cancellationToken);
    }

    /// <summary>
    /// Deletes the login of an installation that was just deleted. It waits for a password request still running for
    /// it (that request saw the installation and may create the login), then deletes the login whatever happens to the
    /// caller's request: the installation is gone, so a retry could not reach the login. A registry that cannot be
    /// reached is logged with the login's name for removal by hand.
    /// </summary>
    public async Task DeleteLoginOfDeletedInstallationAsync(Guid installationId, ILogger logger)
    {
        if (client is null || settings is null) return;
        try
        {
            await using var registryLock = await LockAsync(installationId, CancellationToken.None);
            await DeleteTokenAsync(client, installationId, CancellationToken.None);
        }
        catch (AgentRegistryUnavailableException exception)
        {
            logger.LogWarning(exception,
                "Installation {InstallationId} was deleted but its registry login {TokenName} could not be; delete it by hand.",
                installationId, TokenName(installationId));
        }
    }

    private async Task DeleteTokenAsync(IAgentRegistryClient registry, Guid installationId, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            await registry.DeleteTokenAsync(TokenName(installationId), cancellationToken);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Serializes registry changes per installation across API replicas with a PostgreSQL transaction advisory lock
    /// (released when the returned transaction ends; works through PgBouncer's transaction pooling).
    /// </summary>
    private async Task<IAsyncDisposable> LockAsync(Guid installationId, CancellationToken cancellationToken)
    {
        var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (storage.Database.IsNpgsql())
            {
                var key = $"agent-registry:{installationId:N}";
                await storage.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
            }
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>An empty slot first, else the one that expires first (a password without expiry last).</summary>
    public static string NextSlot(IReadOnlyList<AgentRegistryTokenPassword> passwords)
    {
        var empty = Slots.FirstOrDefault(slot => passwords.All(password => password.Name != slot));
        if (empty is not null) return empty;
        return passwords.Where(password => Slots.Contains(password.Name))
            .OrderBy(password => password.ExpiresAtUtc ?? DateTime.MaxValue).ThenBy(password => password.Name)
            .First().Name;
    }

    private (IAgentRegistryClient Client, AgentRegistrySettings Settings) Require() =>
        client is not null && settings is not null
            ? (client, settings)
            : throw new AgentRegistryUnavailableException($"No agent registry is configured ({AgentRegistrySettings.Section}:ResourceId and {AgentRegistrySettings.Section}:LoginServer).");

    private async Task RequireInstallationAsync(Guid installationId, CancellationToken cancellationToken)
    {
        if (!await storage.Set<Installation>().AnyAsync(installation => installation.Id == installationId, cancellationToken))
            throw new KeyNotFoundException($"Installation {installationId} was not found.");
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TimeoutException
                                              or AuthenticationFailedException or CredentialUnavailableException
                                          // An HTTP client timeout, not the caller giving up.
                                          || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AgentRegistryUnavailableException("The agent registry could not be reached or refused the request.", exception);
        }
    }
}
