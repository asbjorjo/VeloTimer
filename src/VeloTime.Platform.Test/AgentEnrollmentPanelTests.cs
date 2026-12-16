using System.Globalization;
using System.Reflection;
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

public sealed class AgentEnrollmentPanelTests
{
    [Fact]
    public async Task Panel_ShowsAPendingAgentWithItsOutstandingCodeAndActions()
    {
        var html = await Render(Installation("Pending", DateTime.UtcNow.AddHours(20)), canManage: true);

        Assert.Contains("Waiting for enrollment", html);
        Assert.Contains("An unused enrollment code is waiting", html);
        Assert.DoesNotContain("data-testid=\"agent-token-fetched\"", html);
        Assert.Contains("data-testid=\"agent-issue-code\"", html);
        Assert.Contains("data-testid=\"agent-revoke\"", html);
        Assert.DoesNotContain("data-testid=\"agent-reactivate\"", html);
    }

    [Fact]
    public void OperatorLines_AreTheAgentsWholeLocalConfiguration()
    {
        var code = new EnrollmentCodeDTO { AgentId = "x2-new-venue", Code = "VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2" };

        Assert.Equal("VELOTIME_Agent__AgentId=x2-new-venue\nVELOTIME_Agent__EnrollmentCode=VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2",
            AgentEnrollmentPanel.OperatorLines(code));
    }

    [Fact]
    public void EnvFile_HoldsTheComposeVariablesEveryAgentNeeds()
    {
        var code = new EnrollmentCodeDTO
        {
            AgentId = "x2-new-venue",
            Code = "VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2",
            ExpiresAtUtc = new DateTime(2026, 12, 18, 11, 30, 0, DateTimeKind.Utc)
        };

        // A generated value, not a literal: secret scanners flag "PASSWORD=<literal>" in source.
        var databasePassword = AgentEnrollmentPanel.GenerateDatabasePassword();
        var file = AgentEnrollmentPanel.EnvFile(code, databasePassword);
        var settings = file.Split('\n')
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();

        Assert.Equal(
            ["AGENT_ID=x2-new-venue", "ENROLLMENT_CODE=VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2", $"POSTGRES_PASSWORD={databasePassword}"],
            settings);
        Assert.Contains("valid until 2026-12-18 11:30 UTC", file);
        Assert.EndsWith("\n", file);
        Assert.Equal("x2-new-venue.env", AgentEnrollmentPanel.EnvFileName(code));
    }

    [Fact]
    public void GeneratedDatabasePassword_IsLongAlphanumericAndNew()
    {
        var first = AgentEnrollmentPanel.GenerateDatabasePassword();
        var second = AgentEnrollmentPanel.GenerateDatabasePassword();

        Assert.Equal(32, first.Length);
        Assert.All(first, c => Assert.True(char.IsAsciiLetterOrDigit(c), $"'{c}' needs quoting in .env"));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Panel_OffersOnlyReactivationForARevokedAgent()
    {
        var html = await Render(Installation("Revoked", null), canManage: true);

        Assert.Contains("Revoked", html);
        Assert.Contains("data-testid=\"agent-reactivate\"", html);
        Assert.DoesNotContain("data-testid=\"agent-issue-code\"", html);
        Assert.DoesNotContain("data-testid=\"agent-revoke\"", html);
    }

    [Fact]
    public async Task Panel_HidesActionsFromUsersWhoCannotManageTheInstallation()
    {
        var installation = Installation("Active", null);
        installation.AgentTokenFetchedAtUtc = DateTime.UtcNow.AddMinutes(-10);
        var html = await Render(installation, canManage: false);

        Assert.Contains("Enrolled", html);
        Assert.Contains("data-testid=\"agent-token-fetched\"", html);
        Assert.DoesNotContain("data-testid=\"agent-issue-code\"", html);
        Assert.DoesNotContain("data-testid=\"agent-code-pending\"", html);
    }

    private static InstallationDTO Installation(string status, DateTime? codeExpires) => new()
    {
        AgentId = "x2-new-venue", AgentStatus = status, EnrollmentCodeExpiresAtUtc = codeExpires,
        TimingSystem = new TimingSystemDTO { Name = "MyLaps_X2" }
    };

    private static async Task<string> Render(InstallationDTO installation, bool canManage)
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
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(DispatchProxy.Create<IInfrastructureAdministrationService, UnusedService>());
            await using var provider = services.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var output = await renderer.RenderComponentAsync<AgentEnrollmentPanel>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(AgentEnrollmentPanel.Installation)] = installation,
                        [nameof(AgentEnrollmentPanel.CanManage)] = canManage
                    }));
                return output.ToHtmlString();
            });
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    public class UnusedService : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/timing/installations");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
    }
}
