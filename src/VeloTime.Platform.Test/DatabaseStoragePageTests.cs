using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Pages.Admin;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Admin database storage page (statistics data model review).</summary>
public sealed class DatabaseStoragePageTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly DatabaseStorageDTO Storage = new(3L << 30,
    [
        new("statistics", "statistics_entry", 2L << 30, 512L << 20, 1536L << 20, 0, 24_000_000,
            [new("ix_statistics_entry_time_end_id", 1024L << 20), new("pk_statistics_entry", 512L << 20)]),
        new("timing", "passing", 300L << 20, 200L << 20, 100L << 20, 0, -1, [new("pk_passing", 100L << 20)])
    ]);

    [Fact]
    public async Task PageShowsTotalsAndTablesAndIndexesOfTheSelectedTable()
    {
        await using var test = new Harness();
        await test.Run(() =>
        {
            var html = test.Html;
            Assert.Contains("storage-totals", html);
            Assert.Contains("3.0 GiB", html);
            Assert.Contains("2.0 GiB", html);
            Assert.Contains("statistics_entry", html);
            Assert.Contains("24,000,000", html);
            Assert.DoesNotContain(">-1<", html);
            Assert.DoesNotContain("storage-indexes", html);
            return Task.CompletedTask;
        });
        await test.Run(async () =>
        {
            test.Set("_selected", Storage.Tables[0]);
            await test.Invoke("Refresh");
            Assert.Equal(Storage.Tables[0], test.Get<DatabaseTableSizeDTO>("_selected"));
        });
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1,023 B")]
    [InlineData(1536, "1.5 KiB")]
    [InlineData(150L << 20, "150 MiB")]
    [InlineData(23L << 30, "23.0 GiB")]
    public void BytesUseBinaryUnits(long bytes, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try { Assert.Equal(expected, DatabaseStorage.Bytes(bytes)); }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        private readonly HtmlRenderer renderer;
        private HtmlRootComponent root;
        private DatabaseStorage component = default!;
        public string Html => root.ToHtmlString();

        public Harness()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddSingleton<IJSRuntime, NoBrowser>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IStatisticsAdministrationService>((method, _) => method.Name switch
            {
                nameof(IStatisticsAdministrationService.GetDatabaseStorageAsync) => Storage,
                _ => throw new NotSupportedException(method.Name)
            }));
            provider = services.BuildServiceProvider();
            renderer = new(provider, provider.GetRequiredService<ILoggerFactory>());
            Settings = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US", CultureInfo.GetCultureInfo("en-US"));
        }

        private EffectiveDisplaySettings Settings { get; }

        public Task Run(Func<Task> action) => renderer.Dispatcher.InvokeAsync(async () =>
        {
            var culture = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            try
            {
                root = await renderer.RenderComponentAsync<PageHost>(ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(PageHost.Capture)] = (Action<DatabaseStorage>)(value => component = value),
                    [nameof(PageHost.Settings)] = Settings
                }));
                await root.QuiescenceTask;
                await action();
            }
            finally { CultureInfo.CurrentCulture = culture; }
        });

        public void Set(string name, object? value) => typeof(DatabaseStorage).GetField(name, Hidden)!.SetValue(component, value);
        public T Get<T>(string name) => (T)typeof(DatabaseStorage).GetField(name, Hidden)!.GetValue(component)!;
        public Task Invoke(string name) => (Task)typeof(DatabaseStorage).GetMethod(name, Hidden)!.Invoke(component, null)!;
        public async ValueTask DisposeAsync() { await renderer.DisposeAsync(); await provider.DisposeAsync(); }
    }

    public sealed class PageHost : ComponentBase
    {
        [Parameter] public Action<DatabaseStorage>? Capture { get; set; }
        [Parameter] public EffectiveDisplaySettings Settings { get; set; } = default!;
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, "Value", Settings);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                child.OpenComponent<DatabaseStorage>(0);
                child.AddComponentReferenceCapture(1, value => Capture?.Invoke((DatabaseStorage)value));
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
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/statistics/storage");
    }
}
