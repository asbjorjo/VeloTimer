using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The read-only Configuration tab (docs/agent-remote-configuration-plan.md, phase 1).</summary>
public sealed class AgentConfigurationPanelTests
{
    [Fact]
    public async Task Panel_ShowsTheSavedVersionWithSecretsHiddenAndTheAgentsReport()
    {
        var configuration = new AgentConfigurationDTO
        {
            InstallationId = Guid.NewGuid(),
            Schema = new AgentConfigurationSchemaDTO
            {
                AgentType = "Legacy", AgentVersion = "2.9.0", ReportedAtUtc = DateTime.UtcNow, ReportedByThisAgent = true, Sections = []
            },
            Current = new AgentConfigurationVersionDTO
            {
                Version = 3,
                Values = new()
                {
                    ["legacy"] = JsonSerializer.SerializeToElement(new { trackSlug = "sola-arena", pageSize = 1000 }),
                    ["agent"] = JsonSerializer.SerializeToElement(new { replay = new { chunkSize = 500 } })
                },
                SecretKeys = ["legacy.connectionString"],
                CreatedAtUtc = DateTime.UtcNow,
                Comment = "Cut-over date"
            },
            Status = new AgentConfigurationStatusDTO
            {
                Version = 3, State = "Rejected", Errors = ["legacy.pageSize: too large"], LocalOverrides = ["legacy.trackSlug"], ReportedAtUtc = DateTime.UtcNow
            },
            Problems = ["legacy.mode: a value is required."],
            SecretStorageConfigured = false
        };
        var html = await Render(configuration);

        Assert.Contains("Agent Legacy, version 2.9.0", html);
        Assert.Contains("Rejected", html);
        Assert.Contains("legacy.pageSize: too large", html);
        Assert.Contains("Set locally on the agent, so the values here are not used: legacy.trackSlug", html);
        Assert.Contains("data-testid=\"agent-configuration-problems\"", html);
        Assert.Contains("data-testid=\"agent-configuration-no-secret-storage\"", html);
        Assert.Contains("Version 3, saved", html);
        Assert.Contains("Cut-over date", html);
        Assert.Contains("agent.replay.chunkSize", html);
        Assert.Contains("legacy.connectionString", html);
        Assert.Contains("Set (hidden)", html);
    }

    [Fact]
    public async Task Panel_ExplainsAnAgentThatHasNotReportedItsSettings()
    {
        var html = await Render(new AgentConfigurationDTO { InstallationId = Guid.NewGuid(), SecretStorageConfigured = true });

        Assert.Contains("data-testid=\"agent-configuration-no-schema\"", html);
        Assert.Contains("data-testid=\"agent-configuration-no-version\"", html);
        Assert.DoesNotContain("agent-configuration-no-secret-storage", html);
    }

    [Fact]
    public void Rows_FlattenGroupsAndListSecretsWithoutValues()
    {
        var rows = AgentConfigurationPanel.Rows(new AgentConfigurationVersionDTO
        {
            Values = new() { ["x2"] = JsonSerializer.SerializeToElement(new { host = "decoder", decoder = new { port = 3097, enabled = true } }) },
            SecretKeys = ["x2.password"]
        });

        Assert.Equal(["x2.decoder.enabled", "x2.decoder.port", "x2.host", "x2.password"], rows.Select(row => row.Path));
        Assert.Equal(["true", "3097", "decoder", ""], rows.Select(row => row.Value));
        Assert.True(rows[^1].Secret);
    }

    private static async Task<string> Render(AgentConfigurationDTO configuration)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            var service = DispatchProxy.Create<IInfrastructureAdministrationService, ConfigurationService>();
            ((ConfigurationService)(object)service).Configuration = configuration;
            services.AddSingleton(service);
            await using var provider = services.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var output = await renderer.RenderComponentAsync<AgentConfigurationPanel>(ParameterView.FromDictionary(
                    new Dictionary<string, object?> { [nameof(AgentConfigurationPanel.InstallationId)] = configuration.InstallationId }));
                await output.QuiescenceTask;
                return output.ToHtmlString();
            });
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    public class ConfigurationService : DispatchProxy
    {
        public AgentConfigurationDTO? Configuration { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IInfrastructureAdministrationService.GetAgentConfigurationAsync)
                ? Task.FromResult(Configuration!)
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
    }
}
