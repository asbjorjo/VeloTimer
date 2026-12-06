using Azure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VeloTime.Agent.Enrollment;

/// <summary>
/// Keeps the agent's two Service Bus SAS tokens fresh (docs/agent-onboarding-plan.md, sections 3 and 5): send on the
/// agent topic, listen on the agent's control subscription. Refreshes at half-life and, after a failure, retries with
/// backoff capped at <see cref="MaxBackoff"/>. The credentials are updated in place, so the Service Bus clients built on
/// them pick up each new token on their next authorisation without reconnecting.
/// </summary>
public sealed class AgentTokenProvider : BackgroundService
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(1);
    /// <summary>How long start-up waits for the first token before the bus starts anyway (and retries in the background).</summary>
    internal TimeSpan FirstTokenWait { get; set; } = TimeSpan.FromSeconds(15);

    private readonly AgentIdentity identity;
    private readonly AgentEnrollmentClient client;
    private readonly TimeProvider time;
    private readonly ILogger<AgentTokenProvider> logger;
    private int failures;
    private bool warnedExpired;

    public AgentTokenProvider(AgentIdentity identity, AgentEnrollmentClient client, Metrics metrics, TimeProvider time,
        ILogger<AgentTokenProvider> logger)
    {
        this.identity = identity;
        this.client = client;
        this.time = time;
        this.logger = logger;
        // Until the first token arrives the clients hold an expired placeholder; Service Bus refuses it and the outbox
        // keeps the messages, exactly as during any other outage.
        SendCredential = new AzureSasCredential(Placeholder(identity.FullyQualifiedNamespace, identity.AgentTopic));
        ListenCredential = new AzureSasCredential(Placeholder(identity.FullyQualifiedNamespace,
            $"{identity.ControlTopic}/subscriptions/{identity.ControlSubscription}"));
        metrics.ObserveTokenExpired(() => IsExpired);
    }

    /// <summary>Send rights on the agent topic.</summary>
    public AzureSasCredential SendCredential { get; }
    /// <summary>Listen rights on the agent's own control subscription.</summary>
    public AzureSasCredential ListenCredential { get; }
    /// <summary>When the current tokens expire; null before the first token.</summary>
    public DateTime? ExpiresAtUtc { get; private set; }
    public bool IsExpired => ExpiresAtUtc is not { } expires || time.GetUtcNow().UtcDateTime >= expires;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Registered before the message bus, so the first token is usually in place when the bus connects.
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(FirstTokenWait);
        try
        {
            nextDelay = await RefreshAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("No Service Bus token within {Wait}; the agent starts and keeps trying.", FirstTokenWait);
            nextDelay = FirstBackoff;
        }
        await base.StartAsync(cancellationToken);
    }

    private TimeSpan nextDelay = TimeSpan.Zero;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(nextDelay, time, stoppingToken);
                nextDelay = await RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Fetches tokens once and returns how long to wait before the next attempt.</summary>
    internal async Task<TimeSpan> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            var tokens = await client.GetTokensAsync(identity.AgentSecret, cancellationToken);
            SendCredential.Update(tokens.Send.Token);
            ListenCredential.Update(tokens.Listen.Token);
            var expires = Min(tokens.Send.ExpiresAtUtc, tokens.Listen.ExpiresAtUtc);
            ExpiresAtUtc = expires;
            if (failures > 0 || warnedExpired)
                logger.LogInformation("Service Bus tokens refreshed after {Failures} failed attempts; valid until {ExpiresAtUtc:u}.", failures, expires);
            failures = 0;
            warnedExpired = false;
            var lifetime = expires - time.GetUtcNow().UtcDateTime;
            return lifetime > TimeSpan.Zero ? lifetime / 2 : FirstBackoff;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            failures++;
            var backoff = Backoff(failures);
            if (ex is AgentCredentialRefusedException)
                logger.LogError("The Timing API refused agent {AgentId}'s secret: {Detail} If the agent was revoked or re-registered, " +
                    "set a new Agent:EnrollmentCode and restart it. Retrying in {Backoff}.", identity.AgentId, ex.Message, backoff);
            else
                logger.LogWarning(ex, "Could not refresh Service Bus tokens (attempt {Attempt}); retrying in {Backoff}.", failures, backoff);
            if (IsExpired && !warnedExpired && ExpiresAtUtc is not null)
            {
                warnedExpired = true;
                logger.LogWarning("Service Bus tokens expired at {ExpiresAtUtc:u}. Messages wait in the outbox until a token arrives.", ExpiresAtUtc);
            }
            return backoff;
        }
    }

    internal static TimeSpan Backoff(int failures)
    {
        var seconds = Math.Pow(2, Math.Min(failures - 1, 10)) * FirstBackoff.TotalSeconds;
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxBackoff.TotalSeconds));
    }

    private static DateTime Min(DateTime a, DateTime b) => a <= b ? a : b;

    /// <summary>A well-formed token that expired in 1970, so the clients can be built before the first real one.</summary>
    internal static string Placeholder(string? fullyQualifiedNamespace, string entity) =>
        $"SharedAccessSignature sr={Uri.EscapeDataString($"sb://{fullyQualifiedNamespace}/{entity}")}&sig=pending&se=1&skn=pending";
}
