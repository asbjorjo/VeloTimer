using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Account → Security, personal access tokens (api/access-contract.md "Personal access tokens").</summary>
public sealed class PersonalTokenRenderingTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid Live = Guid.Parse("7a000000-0000-4000-8000-000000000001");

    [Fact]
    public async Task Security_ListsTokensWithTheirUseAndEnd()
    {
        await using var test = new Harness([
            new(Live, "Pacing app", [PersonalTokenScopes.LiveRead], Start, null, Start.AddHours(2), null),
            new(Guid.NewGuid(), "Old watch", [PersonalTokenScopes.LiveRead], Start.AddDays(-30), null, null, Start.AddDays(-1)),
            new(Guid.NewGuid(), "Trial", [PersonalTokenScopes.LiveRead], Start.AddDays(-30), Start.AddDays(-2), null, null),
        ]);
        await test.Begin();
        var text = test.Text();

        Assert.Contains("Personal access tokens", text);
        Assert.Contains("Pacing app", text);
        Assert.Contains("last used", text);
        Assert.Contains("never used", text);
        Assert.Contains("revoked", text);
        Assert.Contains("Ended", text); // the trial token's end has passed
        Assert.Single(test.Buttons("Revoke")); // only the live token can be revoked
        Assert.DoesNotContain("You have the most live tokens", text);
        test.Renderer.Check();
    }

    [Fact]
    public async Task Security_RevokesAfterConfirming()
    {
        await using var test = new Harness([new(Live, "Pacing app", [PersonalTokenScopes.LiveRead], Start, null, null, null)]);
        await test.Begin();
        await test.Click("Revoke");
        var revoke = Assert.Single(test.Access.Calls, call => call.Method.Name == nameof(IAccessAdministrationService.RevokeTokenAsync));
        Assert.Equal(Live, revoke.Arguments[0]);
        test.Renderer.Check();
    }

    [Fact]
    public async Task Security_StopsAtTheLimit()
    {
        await using var full = new Harness(Enumerable.Range(0, PersonalTokenLimits.MaxActivePerUser)
            .Select(i => new PersonalTokenDTO(Guid.NewGuid(), $"Token {i}", [PersonalTokenScopes.LiveRead], Start, null, null, null)).ToList());
        await full.Begin();
        Assert.Contains("You have the most live tokens", full.Text());
        Assert.True(full.Renderer.Components<MudButton>().Single(b => full.Renderer.Text(b).Trim() == "New token").Disabled);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        private readonly CultureInfo culture = CultureInfo.CurrentUICulture;
        public readonly EventRenderer Renderer;
        public readonly PlatformServiceTests.TestProxy Access;

        public Harness(IReadOnlyList<PersonalTokenDTO> tokens)
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, args) => method.Name switch
            {
                nameof(IAccessAdministrationService.MyTokensAsync) => tokens,
                nameof(IAccessAdministrationService.RevokeTokenAsync) => null,
                _ => throw new NotSupportedException(method.Name)
            });
            Access = (PlatformServiceTests.TestProxy)(object)access;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(access);
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IDialogService>((method, _) => method.Name == nameof(IDialogService.ShowMessageBoxAsync)
                ? true : throw new NotSupportedException(method.Name)));
            provider = services.BuildServiceProvider();
            Renderer = new(provider, provider.GetRequiredService<ILoggerFactory>());
        }

        public async Task Begin()
        {
            await Renderer.Dispatcher.InvokeAsync(() => Renderer.Start());
            Renderer.Check();
        }

        public string Text() => string.Concat(Renderer.Frames().Where(frame => frame.FrameType == RenderTreeFrameType.Text || frame.FrameType == RenderTreeFrameType.Markup)
            .Select(frame => frame.FrameType == RenderTreeFrameType.Text ? frame.TextContent : frame.MarkupContent));

        public IReadOnlyList<MudButton> Buttons(string text) =>
            Renderer.Components<MudButton>().Where(button => Renderer.Text(button).Trim() == text).ToList();

        public Task Click(string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Click(Buttons(text).Single()));

        public async ValueTask DisposeAsync()
        {
            await Renderer.DisposeAsync();
            await provider.DisposeAsync();
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
        }
    }

    private sealed class Host : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, "Value", DisplayTestRendering.Utc);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                child.OpenComponent<PersonalTokenSettings>(0);
                child.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private sealed class EventRenderer(IServiceProvider services, ILoggerFactory logger) : Renderer(services, logger)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        private readonly List<Exception> errors = [];
        private int root;
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        protected override void HandleException(Exception exception) => errors.Add(exception);
        public void Check() => Assert.Empty(errors);

        public Task Start()
        {
            root = AssignRootComponentId(new Host());
            return RenderRootComponentAsync(root, ParameterView.Empty);
        }

        public IEnumerable<RenderTreeFrame> Frames(int? id = null)
        {
            var all = new List<RenderTreeFrame>();
            Collect(id ?? root, all);
            return all;
        }

        private void Collect(int id, List<RenderTreeFrame> all)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                all.Add(frame);
                if (frame.FrameType == RenderTreeFrameType.Component) Collect(frame.ComponentId, all);
            }
        }

        public IEnumerable<T> Components<T>() => Frames().Where(frame => frame.FrameType == RenderTreeFrameType.Component).Select(frame => frame.Component).OfType<T>();

        private int Id(IComponent component) => Frames().First(frame => frame.FrameType == RenderTreeFrameType.Component && ReferenceEquals(frame.Component, component)).ComponentId;

        public string Text(IComponent component) => string.Concat(Frames(Id(component)).Where(frame => frame.FrameType == RenderTreeFrameType.Text).Select(frame => frame.TextContent));

        public Task Click(IComponent component)
        {
            var frame = Frames(Id(component)).First(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == "onclick" && frame.AttributeEventHandlerId != 0);
            return DispatchEventAsync(frame.AttributeEventHandlerId, null, new MouseEventArgs());
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/profile?tab=security");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}
