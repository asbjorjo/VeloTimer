using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Interface;

namespace VeloTime.Agent.Configuration;

/// <summary>
/// Follows the agent's configuration on the platform (docs/agent-remote-configuration-plan.md, sections 4 and 5):
/// reports the settings schema, fetches new versions on a change notice and on a timer, checks each one as it will run,
/// applies it live or by restarting (exit code <see cref="RestartExitCode"/>), and reports the outcome.
/// </summary>
internal sealed class AgentConfigurationWorker(
    AgentSettingsRegistry registry,
    RemoteConfigurationProvider remote,
    AgentConfigurationClient client,
    AgentIdentity identity,
    AgentConfigurationCache cache,
    AgentConfigurationGate gate,
    IConfiguration configuration,
    IOptionsMonitor<AgentConfigurationOptions> options,
    IOptions<AgentOptions> agent,
    IHostApplicationLifetime lifetime,
    ILogger<AgentConfigurationWorker> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    /// <summary>EX_TEMPFAIL: the service manager should start the agent again.</summary>
    public const int RestartExitCode = 75;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim fetchRequested = new(0, 1);
    private bool schemaReported;
    private int rejectedVersion;
    private AgentConfigurationStatusV1? unsentStatus;

    private IConfigurationRoot Root => (IConfigurationRoot)configuration;

    /// <summary>Fetch now: a <c>ConfigurationChangedV1</c> notice arrived.</summary>
    public void RequestFetch()
    {
        try
        {
            fetchRequested.Release();
        }
        catch (SemaphoreFullException)
        {
            // A fetch is already pending.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ReportSchemaAsync(stoppingToken);
        await CheckStartingVersionAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = schemaReported && unsentStatus is null ? options.CurrentValue.PollInterval : Min(options.CurrentValue.PollInterval, RetryDelay);
            using (var timeout = new CancellationTokenSource(wait, time))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken))
            {
                try
                {
                    await fetchRequested.WaitAsync(linked.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // Poll.
                }
            }
            if (stoppingToken.IsCancellationRequested) return;
            if (!schemaReported) await ReportSchemaAsync(stoppingToken);
            if (unsentStatus is { } status) await ReportAsync(status, stoppingToken);
            await FetchAsync(stoppingToken);
        }
    }

    /// <summary>The version the agent started with: valid opens the gate; none or invalid keeps it closed.</summary>
    internal async Task CheckStartingVersionAsync(CancellationToken cancellationToken)
    {
        if (remote.StartupRejection is { } skipped)
        {
            rejectedVersion = skipped.Version;
            logger.LogError("Configuration version {Version} was not used at start-up: {Errors}", skipped.Version, string.Join(" ", skipped.Errors));
            await ReportAsync(Status(skipped.Version, AgentConfiguration.States.Rejected, skipped.Errors, registry.Flatten(skipped.Candidate)), cancellationToken);
        }
        if (remote.Version == 0)
        {
            logger.LogWarning("No configuration from the platform yet; the agent waits for one. Configure it in Admin → Timing installations.");
            // Timing keeps only the latest status: a rejected start-up version stays the one Admin sees.
            if (remote.StartupRejection is null)
                await ReportAsync(Status(0, AgentConfiguration.States.WaitingForConfiguration), cancellationToken);
            return;
        }
        var errors = registry.Validate(configuration, remote.Current);
        if (errors.Count > 0)
        {
            rejectedVersion = remote.Version;
            logger.LogError("Configuration version {Version} is not valid here: {Errors}", remote.Version, string.Join(" ", errors));
            await ReportAsync(Status(remote.Version, AgentConfiguration.States.Rejected, errors), cancellationToken);
            return;
        }
        // Only a version that passed is kept for the next start without the platform.
        await SaveToCacheAsync(remote.Current!, cancellationToken);
        gate.Open();
        logger.LogInformation("Running configuration version {Version}.", remote.Version);
        await ReportAsync(Status(remote.Version, AgentConfiguration.States.Applied), cancellationToken);
    }

    /// <summary>Fetches the saved configuration and applies it when it is new.</summary>
    internal async Task FetchAsync(CancellationToken cancellationToken)
    {
        AgentConfigurationV1? fetched;
        try
        {
            fetched = await client.GetAsync(identity.AgentSecret, remote.Version, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not fetch the configuration; keeping version {Version}.", remote.Version);
            return;
        }
        if (fetched is null || fetched.Version == remote.Version || fetched.Version == rejectedVersion || fetched.Version == 0) return;
        await ApplyAsync(fetched, cancellationToken);
    }

    internal async Task ApplyAsync(AgentConfigurationV1 next, CancellationToken cancellationToken)
    {
        var settings = registry.Flatten(next);
        var errors = registry.Validate(remote.Preview(Root, settings), next);
        if (errors.Count > 0)
        {
            rejectedVersion = next.Version;
            logger.LogError("Rejected configuration version {Version}; keeping version {Current}: {Errors}",
                next.Version, remote.Version, string.Join(" ", errors));
            await ReportAsync(Status(next.Version, AgentConfiguration.States.Rejected, errors, settings), cancellationToken);
            return;
        }

        await SaveToCacheAsync(next, cancellationToken);
        // A change hidden by a local source changes nothing that runs, so it needs no restart.
        var restart = settings.Keys.Concat(remote.Settings.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(key => Changed(key, settings) && Restart(key, settings) is not null && !remote.IsOverridden(Root, key))
            .Select(key => Restart(key, settings)!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (restart.Count > 0)
        {
            logger.LogWarning("Configuration version {Version} changes {Settings}; restarting to apply it.", next.Version, string.Join(", ", restart));
            await ReportAsync(Status(next.Version, AgentConfiguration.States.RestartPending, settings: settings), cancellationToken);
            Environment.ExitCode = RestartExitCode;
            lifetime.StopApplication();
            return;
        }

        remote.Apply(next);
        rejectedVersion = 0;
        gate.Open();
        logger.LogInformation("Applied configuration version {Version}.", next.Version);
        await ReportAsync(Status(next.Version, AgentConfiguration.States.Applied), cancellationToken);
    }

    private async Task SaveToCacheAsync(AgentConfigurationV1 version, CancellationToken cancellationToken)
    {
        try
        {
            await cache.SaveAsync(version, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not cache configuration version {Version}; a start without the platform uses an older one.", version.Version);
        }
    }

    private bool Changed(string key, IReadOnlyDictionary<string, AgentSettingsRegistry.Setting> next) =>
        remote.Settings.TryGetValue(key, out var before) != next.TryGetValue(key, out var after) || before.Value != after.Value;

    /// <summary>The setting behind <paramref name="key"/> when a change to it needs a restart.</summary>
    private string? Restart(string key, IReadOnlyDictionary<string, AgentSettingsRegistry.Setting> next) =>
        next.TryGetValue(key, out var after) && after.Restart ? after.Path
        : remote.Settings.TryGetValue(key, out var before) && before.Restart ? before.Path
        : null;

    private async Task ReportSchemaAsync(CancellationToken cancellationToken)
    {
        try
        {
            await client.ReportSchemaAsync(identity.AgentSecret, new AgentConfigurationSchemaReportV1
            {
                AgentType = agent.Value.AgentType,
                AgentVersion = string.IsNullOrWhiteSpace(agent.Value.AgentVersion) ? AgentVersion.Default() : agent.Value.AgentVersion!,
                Sections = registry.Schemas()
            }, cancellationToken);
            schemaReported = true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not report the settings schema; retrying.");
        }
    }

    /// <param name="settings">The reported version's settings when it is not the one running (rejected, restart pending).</param>
    private AgentConfigurationStatusV1 Status(int version, string state, List<string>? errors = null,
        IReadOnlyDictionary<string, AgentSettingsRegistry.Setting>? settings = null) => new()
    {
        Version = version,
        State = state,
        Errors = errors ?? [],
        LocalOverrides = remote.LocalOverrides(Root, settings ?? remote.Settings)
    };

    private async Task ReportAsync(AgentConfigurationStatusV1 status, CancellationToken cancellationToken)
    {
        try
        {
            await client.ReportStatusAsync(identity.AgentSecret, status, cancellationToken);
            unsentStatus = null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            unsentStatus = status;
            logger.LogWarning(exception, "Could not report configuration status {State} for version {Version}; retrying.", status.State, status.Version);
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a <= b ? a : b;
}
