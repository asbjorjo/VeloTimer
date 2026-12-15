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

/// <summary>The agent images section of the installation's Agent access tab (docs/agent-registry-access-plan.md).</summary>
public sealed class AgentRegistryPanelTests
{
    [Fact]
    public async Task Panel_SaysWhenNoRegistryIsSetUp()
    {
        var html = await Render(new AgentRegistryAccessDTO { Configured = false }, canManage: true);

        Assert.Contains("data-testid=\"agent-registry-not-configured\"", html);
        Assert.DoesNotContain("data-testid=\"agent-registry-issue\"", html);
    }

    [Fact]
    public async Task Panel_OffersALoginWhenNoneIsIssued()
    {
        var html = await Render(new AgentRegistryAccessDTO
        {
            Configured = true, LoginServer = "velotimeagents.azurecr.io", Username = "agent-0123",
            Images = ["velotimeagents.azurecr.io/agents/velotime-agent-x2"]
        }, canManage: true);

        Assert.Contains("Create registry login", html);
        Assert.Contains("velotimeagents.azurecr.io/agents/velotime-agent-x2", html);
        Assert.DoesNotContain("data-testid=\"agent-registry-revoke\"", html);
        Assert.DoesNotContain("data-testid=\"agent-registry-user\"", html);
    }

    [Fact]
    public async Task Panel_ShowsAnIssuedLoginWithItsPasswordsButNoValues()
    {
        var html = await Render(new AgentRegistryAccessDTO
        {
            Configured = true, Issued = true, LoginServer = "velotimeagents.azurecr.io", Username = "agent-0123",
            Passwords =
            [
                new AgentRegistryPasswordInfoDTO { Name = "password1", ExpiresAtUtc = new DateTime(2027, 12, 15, 12, 0, 0, DateTimeKind.Utc) },
                new AgentRegistryPasswordInfoDTO { Name = "password2" }
            ]
        }, canManage: true);

        Assert.Contains("Registry velotimeagents.azurecr.io, user name agent-0123.", html);
        Assert.Equal(2, html.Split("data-testid=\"agent-registry-password\"").Length - 1);
        Assert.Contains("Password password2 has no expiry date.", html);
        Assert.Contains("New password", html);
        Assert.Contains("data-testid=\"agent-registry-revoke\"", html);
    }

    [Fact]
    public async Task Panel_HidesActionsFromUsersWhoCannotManageTheInstallation()
    {
        var html = await Render(new AgentRegistryAccessDTO { Configured = true, Issued = true, LoginServer = "r.azurecr.io", Username = "agent-0123" }, canManage: false);

        Assert.DoesNotContain("data-testid=\"agent-registry-issue\"", html);
        Assert.DoesNotContain("data-testid=\"agent-registry-revoke\"", html);
    }

    [Fact]
    public void LoginCommand_ReadsThePasswordFromStandardInput()
    {
        // Generated per run: a fixed password literal next to a user name reads as a leaked credential to secret scanners.
        var password = Guid.NewGuid().ToString("N");
        var command = AgentRegistryPanel.LoginCommand(new AgentRegistryPasswordDTO
        {
            LoginServer = "velotimeagents.azurecr.io", Username = "agent-0123", Password = password, PasswordName = "password1"
        });

        Assert.Equal("docker login velotimeagents.azurecr.io --username agent-0123 --password-stdin", command);
        Assert.DoesNotContain(password, command);
    }

    private static async Task<string> Render(AgentRegistryAccessDTO access, bool canManage)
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
            var service = DispatchProxy.Create<IInfrastructureAdministrationService, RegistryService>();
            ((RegistryService)(object)service).Access = access;
            services.AddSingleton(service);
            await using var provider = services.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var output = await renderer.RenderComponentAsync<AgentRegistryPanel>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(AgentRegistryPanel.InstallationId)] = Guid.NewGuid(),
                        [nameof(AgentRegistryPanel.CanManage)] = canManage
                    }));
                await output.QuiescenceTask;
                return output.ToHtmlString();
            });
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    public class RegistryService : DispatchProxy
    {
        public AgentRegistryAccessDTO? Access { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IInfrastructureAdministrationService.GetAgentRegistryAccessAsync) => Task.FromResult(Access!),
            _ => throw new NotSupportedException(targetMethod?.Name)
        };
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
