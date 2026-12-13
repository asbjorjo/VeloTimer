using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Timing.Messaging;
using VeloTime.Module.Timing.Model;

namespace VeloTime.Workers.Test;

/// <summary>Per-agent control subscriptions (docs/agent-onboarding-plan.md, phase 3).</summary>
public sealed class AgentSubscriptionReconcilerTests
{
    [Fact]
    public async Task Reconcile_CreatesActiveDeletesRevokedAndRemovedAndLeavesOthersAlone()
    {
        var administration = new FakeAdministration();
        administration.Add("revoked-agent", managed: true);
        administration.Add("removed-agent", managed: true);
        administration.Add("pending-agent", managed: false);
        administration.Add("hand-made", managed: false);
        var reconciler = Reconciler(administration);

        await reconciler.ReconcileAsync(new Dictionary<string, AgentStatus>
        {
            ["new-agent"] = AgentStatus.Active,
            ["revoked-agent"] = AgentStatus.Revoked,
            ["pending-agent"] = AgentStatus.Pending
        }, CancellationToken.None);

        Assert.Equal(["hand-made", "new-agent", "pending-agent"], administration.Subscriptions.Keys.Order());
        var created = administration.Subscriptions["new-agent"];
        Assert.True(created.Managed);
        Assert.Equal([new AgentSubscriptionRule("default", "new-agent")], created.Rules);
        Assert.False(administration.Subscriptions["hand-made"].Managed);
        Assert.Contains("delete:removed-agent", administration.Calls);
        Assert.Contains("delete:revoked-agent", administration.Calls);
    }

    [Fact]
    public async Task Reconcile_AdoptsAnActiveAgentsSubscriptionAndRepairsItsRules()
    {
        var administration = new FakeAdministration();
        // As the dev topology patch declared it: a catch-all and per-message rules without the agent filter.
        administration.Add("x2-sola-dev", managed: false,
            new AgentSubscriptionRule("$Default", null), new AgentSubscriptionRule("PauseAgentCommand", null));
        administration.Add("other-agent", managed: true, new AgentSubscriptionRule("default", "someone-else"));
        var reconciler = Reconciler(administration);

        await reconciler.ReconcileAsync(new Dictionary<string, AgentStatus>
        {
            ["x2-sola-dev"] = AgentStatus.Active,
            ["other-agent"] = AgentStatus.Active
        }, CancellationToken.None);

        Assert.True(administration.Subscriptions["x2-sola-dev"].Managed);
        Assert.Equal([new AgentSubscriptionRule("default", "x2-sola-dev")], administration.Subscriptions["x2-sola-dev"].Rules);
        Assert.Equal([new AgentSubscriptionRule("default", "other-agent")], administration.Subscriptions["other-agent"].Rules);
        // The agent's filter goes in before the catch-all comes out.
        Assert.True(administration.Calls.IndexOf("create-rule:x2-sola-dev") < administration.Calls.IndexOf("delete-rule:x2-sola-dev:$Default"));

        administration.Calls.Clear();
        await reconciler.ReconcileAsync(new Dictionary<string, AgentStatus> { ["x2-sola-dev"] = AgentStatus.Active, ["other-agent"] = AgentStatus.Active },
            CancellationToken.None);
        Assert.DoesNotContain(administration.Calls, call => !call.StartsWith("rules:", StringComparison.Ordinal));
    }

    [Fact]
    public void AgentIdOf_ReadsOnlyAPlainAgentIdCorrelationFilter()
    {
        Assert.Equal("x2", ServiceBusAgentSubscriptionAdministration.AgentIdOf(Rule(new CorrelationRuleFilter { ApplicationProperties = { ["AgentId"] = "x2" } })));
        Assert.Null(ServiceBusAgentSubscriptionAdministration.AgentIdOf(Rule(new CorrelationRuleFilter { Subject = "x", ApplicationProperties = { ["AgentId"] = "x2" } })));
        Assert.Null(ServiceBusAgentSubscriptionAdministration.AgentIdOf(Rule(new CorrelationRuleFilter { ApplicationProperties = { ["AgentId"] = "x2", ["MessageName"] = "Pause" } })));
        Assert.Null(ServiceBusAgentSubscriptionAdministration.AgentIdOf(Rule(new SqlRuleFilter("AgentId = 'x2'"))));
        Assert.Null(ServiceBusAgentSubscriptionAdministration.AgentIdOf(Rule(new TrueRuleFilter())));
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKeyName=m;SharedAccessKey=a2V5", null, true)]
    [InlineData("Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKeyName=m;SharedAccessKey=a2V5", "false", false)]
    public void Registration_RunsOnlyWithAManagementConnection(string? connectionString, string? enabled, bool expected)
    {
        var builder = Host.CreateApplicationBuilder();
        var settings = new Dictionary<string, string?> { ["ConnectionStrings:MessageBusManagement"] = connectionString };
        if (enabled is not null) settings["Timing:AgentSubscriptions:Enabled"] = enabled;
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddAgentSubscriptionReconciler();
        Assert.Equal(expected, builder.Services.Any(s => s.ImplementationType == typeof(AgentSubscriptionReconciler)));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("false", false)]
    public void Registration_RunsWithTheProcessorsAzureIdentity(string? enabled, bool expected)
    {
        var tokenPath = Path.GetTempFileName();
        try
        {
            var builder = Host.CreateApplicationBuilder();
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:MessageBusManagement"] = null,
                ["MessageBus:FullyQualifiedNamespace"] = "velotime-test.servicebus.windows.net",
                ["AzureIdentity:TenantId"] = "tenant",
                ["AzureIdentity:ClientId"] = "managed-identity",
                ["AzureIdentity:KeycloakClientId"] = "velotime.azure.timing-processor",
                ["AzureIdentity:TokenPath"] = tokenPath,
                ["ConnectionStrings:keycloak"] = "https://identity.test.invalid/realms/velotime",
            };
            if (enabled is not null) settings["Timing:AgentSubscriptions:Enabled"] = enabled;
            builder.Configuration.AddInMemoryCollection(settings);
            builder.AddAgentSubscriptionReconciler();
            Assert.Equal(expected, builder.Services.Any(s => s.ImplementationType == typeof(AgentSubscriptionReconciler)));
        }
        finally
        {
            File.Delete(tokenPath);
        }
    }

    private static RuleProperties Rule(RuleFilter filter) => ServiceBusModelFactory.RuleProperties("rule", filter);

    private static AgentSubscriptionReconciler Reconciler(FakeAdministration administration) =>
        new(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), administration,
            new AgentSubscriptionOptions(), NullLogger<AgentSubscriptionReconciler>.Instance);

    private sealed class FakeAdministration : IAgentSubscriptionAdministration
    {
        public sealed class Subscription
        {
            public bool Managed { get; set; }
            public List<AgentSubscriptionRule> Rules { get; } = [];
        }

        public Dictionary<string, Subscription> Subscriptions { get; } = new(StringComparer.Ordinal);
        public List<string> Calls { get; } = [];

        public void Add(string name, bool managed, params AgentSubscriptionRule[] rules)
        {
            var subscription = new Subscription { Managed = managed };
            subscription.Rules.AddRange(rules.Length > 0 ? rules : [new AgentSubscriptionRule("default", name)]);
            Subscriptions[name] = subscription;
        }

        public Task<IReadOnlyList<AgentSubscription>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AgentSubscription>>(Subscriptions.Select(s => new AgentSubscription(s.Key, s.Value.Managed)).ToList());

        public Task CreateAsync(string agentId, CancellationToken cancellationToken)
        {
            Calls.Add($"create:{agentId}");
            Add(agentId, managed: true);
            return Task.CompletedTask;
        }

        public Task MarkManagedAsync(string agentId, CancellationToken cancellationToken)
        {
            Calls.Add($"adopt:{agentId}");
            Subscriptions[agentId].Managed = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AgentSubscriptionRule>> GetRulesAsync(string agentId, CancellationToken cancellationToken)
        {
            Calls.Add($"rules:{agentId}");
            return Task.FromResult<IReadOnlyList<AgentSubscriptionRule>>(Subscriptions[agentId].Rules.ToList());
        }

        public Task CreateRuleAsync(string agentId, CancellationToken cancellationToken)
        {
            Calls.Add($"create-rule:{agentId}");
            var rules = Subscriptions[agentId].Rules;
            rules.RemoveAll(r => r.Name == "default");
            rules.Add(new AgentSubscriptionRule("default", agentId));
            return Task.CompletedTask;
        }

        public Task DeleteRuleAsync(string agentId, string ruleName, CancellationToken cancellationToken)
        {
            Calls.Add($"delete-rule:{agentId}:{ruleName}");
            Subscriptions[agentId].Rules.RemoveAll(r => r.Name == ruleName);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string agentId, CancellationToken cancellationToken)
        {
            Calls.Add($"delete:{agentId}");
            Subscriptions.Remove(agentId);
            return Task.CompletedTask;
        }
    }
}
