using System.Globalization;
using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Pages.Admin;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Admin page for undelivered (dead-lettered) messages.</summary>
public sealed class DeadLettersPageTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly (string, string) Timing = ("velotime-agent", "timing");

    [Fact]
    public async Task FirstQueueWithMessagesOpens_WithReasonsInPlainWords()
    {
        await using var test = new Harness();
        await test.Run(() =>
        {
            var html = test.Html;
            Assert.Contains("velotime-timing / statistics", html);
            Assert.Contains("Messages in velotime-agent / timing", html);
            Assert.Contains("PassingObservedV1", html);
            Assert.Contains("Agent x2-sola · loop-4", WebUtility.HtmlDecode(html));
            Assert.Contains("Failed on every delivery attempt", html);
            Assert.DoesNotContain("MaxDeliveryCountExceeded", html);
            Assert.DoesNotContain("dead-letters-more", html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ResubmitAndDelete_AskFirst_AndActOldestFirst()
    {
        await using var test = new Harness { Confirm = false };
        await test.Run(async () =>
        {
            await test.Act(true, 3, 1);
            Assert.Empty(test.Service.Actions);

            test.Confirm = true;
            await test.Act(true, 3, 1);
            await test.Act(false, 2);

            Assert.Equal([true, false], test.Service.Actions.Select(action => action.Resubmit));
            Assert.Equal([1, 3], test.Service.Actions[0].SequenceNumbers);
            Assert.Equal(7, test.Service.Queues[Timing].Count);
            Assert.Equal(["Resubmitted 2 of 2 messages.", "Deleted 1 of 1 messages."], test.Messages);
        });
    }

    [Fact]
    public async Task MessagesNotReached_AreTriedOnceMore_AndTheRestIsReported()
    {
        await using var test = new Harness();
        test.Service.Reach = 2;
        await test.Run(async () =>
        {
            await test.Act(false, 1, 2, 3, 4, 5);

            Assert.Equal([[1, 2, 3, 4, 5], [3, 4, 5]], test.Service.Actions.Select(action => action.SequenceNumbers.ToArray()));
            Assert.Equal(["Deleted 4 of 5 messages."], test.Messages);
        });
    }

    [Fact]
    public async Task LongSelections_AreSentInChunks()
    {
        await using var test = new Harness();
        test.Service.Queues[Timing] = [.. Enumerable.Range(1, 250).Select(n => FakeDeadLetterService.Letter(n, "PassingObservedV1", null, null, null, null))];
        await test.Run(async () =>
        {
            Assert.Contains("dead-letters-more", test.Html);
            await test.Invoke("LoadMore");
            Assert.Equal(200, test.Get<List<DeadLetterDTO>>("_messages").Count);
            await test.Act(true, [.. Enumerable.Range(1, 250).Select(n => (long)n)]);

            Assert.Equal([100, 100, 50], test.Service.Actions.Select(action => action.SequenceNumbers.Count));
            Assert.Empty(test.Service.Queues[Timing]);
        });
    }

    [Fact]
    public async Task AQueueThatCannotBeRead_SaysSo_NextToTheOthers()
    {
        await using var test = new Harness();
        test.Service.Unavailable = ("velotime-timing", "statistics");
        await test.Run(() =>
        {
            Assert.Contains("Could not be read", test.Html);
            Assert.Contains("Messages in velotime-agent / timing", test.Html);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task UnavailableServiceBus_ShowsTheReason()
    {
        await using var test = new Harness();
        test.Service.Failure = new HttpRequestException("Its identity needs the Azure Service Bus Data Receiver role.", null, HttpStatusCode.ServiceUnavailable);
        await test.Run(() =>
        {
            Assert.Contains("The queues are not available: Its identity needs the Azure Service Bus Data Receiver role.", test.Html);
            return Task.CompletedTask;
        });
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        private readonly HtmlRenderer renderer;
        private readonly EffectiveDisplaySettings settings =
            EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo("en-US"));
        private HtmlRootComponent root;
        private DeadLetters component = default!;
        public FakeDeadLetterService Service { get; } = new();
        public bool Confirm { get; set; } = true;
        public List<string> Messages { get; } = [];
        public string Html => root.ToHtmlString();

        public Harness()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddSingleton<IJSRuntime, NoBrowser>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton<IDeadLetterService>(Service);
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IDialogService>((method, _) => method.Name switch
            {
                nameof(IDialogService.ShowMessageBoxAsync) => (bool?)Confirm,
                _ => null
            }));
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<ISnackbar>((method, arguments) =>
            {
                if (method.Name == nameof(ISnackbar.Add)) Messages.Add((string)arguments[0]!);
                return null;
            }));
            provider = services.BuildServiceProvider();
            renderer = new(provider, provider.GetRequiredService<ILoggerFactory>());
        }

        public Task Run(Func<Task> action) => renderer.Dispatcher.InvokeAsync(async () =>
        {
            var culture = CultureInfo.CurrentCulture;
            var uiCulture = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            try
            {
                root = await renderer.RenderComponentAsync<PageHost>(ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(PageHost.Capture)] = (Action<DeadLetters>)(value => component = value),
                    [nameof(PageHost.Settings)] = settings
                }));
                await root.QuiescenceTask;
                await action();
            }
            finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture); }
        });

        public Task Act(bool resubmit, params long[] sequenceNumbers) => Invoke("Act", resubmit, sequenceNumbers);
        public T Get<T>(string name) => (T)typeof(DeadLetters).GetField(name, Hidden)!.GetValue(component)!;
        public Task Invoke(string name, params object[] arguments) => (Task)typeof(DeadLetters).GetMethod(name, Hidden)!.Invoke(component, arguments)!;
        public async ValueTask DisposeAsync() { await renderer.DisposeAsync(); await provider.DisposeAsync(); }
    }

    public sealed class PageHost : ComponentBase
    {
        [Parameter] public Action<DeadLetters>? Capture { get; set; }
        [Parameter] public EffectiveDisplaySettings Settings { get; set; } = default!;
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, "Value", Settings);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                child.OpenComponent<DeadLetters>(0);
                child.AddComponentReferenceCapture(1, value => Capture?.Invoke((DeadLetters)value));
                child.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => throw new JSDisconnectedException("Static renderer.");
        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken token, object?[]? args) => throw new JSDisconnectedException("Static renderer.");
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/dead-letters");
    }
}
