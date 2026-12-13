using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VeloTime.Agent.Interface;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Messaging;

/// <summary>A subscription on the control topic, as the reconciler sees it.</summary>
public sealed record AgentSubscription(string Name, bool Managed);

/// <summary>A rule on an agent's control subscription: its name and, for an AgentId correlation filter, the agent ID.</summary>
public sealed record AgentSubscriptionRule(string Name, string? AgentId);

/// <summary>Narrow seam over <see cref="ServiceBusAdministrationClient"/> for the control topic's subscriptions.</summary>
public interface IAgentSubscriptionAdministration
{
    Task<IReadOnlyList<AgentSubscription>> ListAsync(CancellationToken cancellationToken);
    /// <summary>Creates the agent's subscription, marked as managed, with the <see cref="AgentSubscriptionReconciler.RuleName"/> rule.</summary>
    Task CreateAsync(string agentId, CancellationToken cancellationToken);
    Task MarkManagedAsync(string agentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentSubscriptionRule>> GetRulesAsync(string agentId, CancellationToken cancellationToken);
    Task CreateRuleAsync(string agentId, CancellationToken cancellationToken);
    Task DeleteRuleAsync(string agentId, string ruleName, CancellationToken cancellationToken);
    Task DeleteAsync(string agentId, CancellationToken cancellationToken);
}

public sealed class AgentSubscriptionOptions
{
    public const string Section = "Timing:AgentSubscriptions";
    /// <summary>Off leaves control subscriptions to the agents (static mode). On by default when a management connection is configured.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>How often the agents' registration state is read; a change reconciles at once.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>How often the subscriptions are reconciled anyway, to repair drift.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Owns the per-agent subscriptions on <c>velotime-agent-control</c> (docs/agent-onboarding-plan.md, section 4). Every
/// <see cref="AgentStatus.Active"/> installation gets a subscription named after its agent ID with one rule, an
/// <c>AgentId</c> correlation filter; revoked agents and deleted installations lose theirs. Pending agents are left
/// alone, and subscriptions that match no installation and were not made here are logged, never touched. Agents get
/// Listen tokens only, so they cannot make or change subscriptions themselves.
/// </summary>
public sealed class AgentSubscriptionReconciler(IServiceScopeFactory scopes, IAgentSubscriptionAdministration administration,
    AgentSubscriptionOptions options, ILogger<AgentSubscriptionReconciler> logger, TimeProvider? timeProvider = null) : BackgroundService
{
    /// <summary>The rule name SlimMessageBus gives a correlation filter, so a self-provisioned subscription already matches.</summary>
    public const string RuleName = "default";
    /// <summary>User metadata that marks a subscription as made by the reconciler.</summary>
    public const string ManagedMarker = "velotime:agent-subscription";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly HashSet<string> _reportedUnknown = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? applied = null;
        var lastSweep = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var agents = await ReadAgentsAsync(stoppingToken);
                var signature = string.Join(';', agents.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}"));
                if (signature != applied || _time.GetUtcNow() - lastSweep >= options.SweepInterval)
                {
                    await ReconcileAsync(agents, stoppingToken);
                    applied = signature;
                    lastSweep = _time.GetUtcNow();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                // Retried on the next poll; a Service Bus or database outage must not stop the processor.
                logger.LogWarning(exception, "Reconciling agent control subscriptions failed; retrying in {Interval}.", options.PollInterval);
                applied = null;
            }
            try { await Task.Delay(options.PollInterval, _time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<Dictionary<string, AgentStatus>> ReadAgentsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        return await storage.Set<Installation>().AsNoTracking()
            .Where(i => i.AgentId != "")
            .ToDictionaryAsync(i => i.AgentId, i => i.AgentStatus, StringComparer.Ordinal, cancellationToken);
    }

    /// <summary>Makes the control topic's subscriptions match the agents' registration state.</summary>
    public async Task ReconcileAsync(IReadOnlyDictionary<string, AgentStatus> agents, CancellationToken cancellationToken)
    {
        var existing = (await administration.ListAsync(cancellationToken)).ToDictionary(s => s.Name, StringComparer.Ordinal);
        foreach (var subscription in existing.Values)
        {
            agents.TryGetValue(subscription.Name, out var status);
            var known = agents.ContainsKey(subscription.Name);
            if (known && status == AgentStatus.Active)
            {
                await EnsureRulesAsync(subscription.Name, cancellationToken);
                if (!subscription.Managed)
                {
                    await administration.MarkManagedAsync(subscription.Name, cancellationToken);
                    logger.LogInformation("Adopted the control subscription of agent {AgentId}.", subscription.Name);
                }
            }
            else if (known && status == AgentStatus.Revoked || !known && subscription.Managed)
            {
                await administration.DeleteAsync(subscription.Name, cancellationToken);
                logger.LogInformation("Deleted the control subscription of {Reason} agent {AgentId}.",
                    known ? "revoked" : "removed", subscription.Name);
            }
            else if (!known && _reportedUnknown.Add(subscription.Name))
            {
                logger.LogWarning("Control subscription {Subscription} matches no installation and was not made by VeloTime; leaving it alone.",
                    subscription.Name);
            }
        }
        foreach (var (agentId, status) in agents)
        {
            if (status != AgentStatus.Active || existing.ContainsKey(agentId)) continue;
            await administration.CreateAsync(agentId, cancellationToken);
            logger.LogInformation("Created the control subscription of agent {AgentId}.", agentId);
        }
    }

    private async Task EnsureRulesAsync(string agentId, CancellationToken cancellationToken)
    {
        var rules = await administration.GetRulesAsync(agentId, cancellationToken);
        // The filter goes in before anything else comes out, so the agent never sees a catch-all.
        if (!rules.Any(r => r.Name == RuleName && r.AgentId == agentId))
            await administration.CreateRuleAsync(agentId, cancellationToken);
        foreach (var rule in rules.Where(r => r.Name != RuleName))
            await administration.DeleteRuleAsync(agentId, rule.Name, cancellationToken);
    }
}

/// <summary>The control topic's subscriptions through <see cref="ServiceBusAdministrationClient"/>.</summary>
public sealed class ServiceBusAgentSubscriptionAdministration(ServiceBusAdministrationClient client) : IAgentSubscriptionAdministration
{
    private const string Topic = AgentControl.Topic;

    public async Task<IReadOnlyList<AgentSubscription>> ListAsync(CancellationToken cancellationToken)
    {
        var subscriptions = new List<AgentSubscription>();
        await foreach (var subscription in client.GetSubscriptionsAsync(Topic, cancellationToken))
            subscriptions.Add(new AgentSubscription(subscription.SubscriptionName,
                subscription.UserMetadata == AgentSubscriptionReconciler.ManagedMarker));
        return subscriptions;
    }

    public async Task CreateAsync(string agentId, CancellationToken cancellationToken)
    {
        try
        {
            await client.CreateSubscriptionAsync(new CreateSubscriptionOptions(Topic, agentId)
            {
                UserMetadata = AgentSubscriptionReconciler.ManagedMarker
            }, Rule(agentId), cancellationToken);
        }
        // Another replica or the agent itself got there first; the next sweep checks its rules and adopts it.
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists) { }
    }

    public async Task MarkManagedAsync(string agentId, CancellationToken cancellationToken)
    {
        SubscriptionProperties subscription = await client.GetSubscriptionAsync(Topic, agentId, cancellationToken);
        subscription.UserMetadata = AgentSubscriptionReconciler.ManagedMarker;
        await client.UpdateSubscriptionAsync(subscription, cancellationToken);
    }

    public async Task<IReadOnlyList<AgentSubscriptionRule>> GetRulesAsync(string agentId, CancellationToken cancellationToken)
    {
        var rules = new List<AgentSubscriptionRule>();
        await foreach (var rule in client.GetRulesAsync(Topic, agentId, cancellationToken))
            rules.Add(new AgentSubscriptionRule(rule.Name, AgentIdOf(rule)));
        return rules;
    }

    public async Task CreateRuleAsync(string agentId, CancellationToken cancellationToken)
    {
        try { await client.CreateRuleAsync(Topic, agentId, Rule(agentId), cancellationToken); }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists)
        {
            // A rule named "default" with another filter: replace it.
            await client.DeleteRuleAsync(Topic, agentId, AgentSubscriptionReconciler.RuleName, cancellationToken);
            await client.CreateRuleAsync(Topic, agentId, Rule(agentId), cancellationToken);
        }
    }

    public async Task DeleteRuleAsync(string agentId, string ruleName, CancellationToken cancellationToken)
    {
        try { await client.DeleteRuleAsync(Topic, agentId, ruleName, cancellationToken); }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityNotFound) { }
    }

    public async Task DeleteAsync(string agentId, CancellationToken cancellationToken)
    {
        try { await client.DeleteSubscriptionAsync(Topic, agentId, cancellationToken); }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityNotFound) { }
    }

    private static CreateRuleOptions Rule(string agentId) => new(AgentSubscriptionReconciler.RuleName, new CorrelationRuleFilter
    {
        ApplicationProperties = { [AgentControl.AgentIdHeader] = agentId }
    });

    /// <summary>The agent ID of a correlation filter on <c>AgentId</c> alone; null for any other filter.</summary>
    public static string? AgentIdOf(RuleProperties rule) =>
        rule.Filter is CorrelationRuleFilter { ApplicationProperties.Count: 1 } filter
        && filter.CorrelationId is null && filter.MessageId is null && filter.To is null && filter.ReplyTo is null
        && filter.Subject is null && filter.SessionId is null && filter.ReplyToSessionId is null && filter.ContentType is null
        && filter.ApplicationProperties.TryGetValue(AgentControl.AgentIdHeader, out var value)
            ? value as string
            : null;
}

public static class AgentSubscriptionRegistration
{
    public const string ConnectionStringName = "MessageBusManagement";

    /// <summary>
    /// Runs the reconciler when a Manage-rights connection is configured and <c>Timing:AgentSubscriptions:Enabled</c> is
    /// not false: the processor's Azure identity (which then needs Azure Service Bus Data Owner) or
    /// <c>ConnectionStrings:MessageBusManagement</c>. Without either, agents keep provisioning their own subscriptions
    /// (static mode, local development).
    /// </summary>
    public static IHostApplicationBuilder AddAgentSubscriptionReconciler(this IHostApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(AgentSubscriptionOptions.Section).Get<AgentSubscriptionOptions>() ?? new();
        if (!options.Enabled) return builder;
        var connection = MessageBusConnection.From(builder.Configuration, ConnectionStringName);
        if (!connection.IsConfigured) return builder;
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IAgentSubscriptionAdministration>(
            new ServiceBusAgentSubscriptionAdministration(connection.CreateAdministrationClient()));
        builder.Services.AddHostedService<AgentSubscriptionReconciler>();
        return builder;
    }
}
