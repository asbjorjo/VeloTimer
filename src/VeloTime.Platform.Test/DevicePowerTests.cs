using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public sealed class DevicePowerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Average_InterpolatesOverTheExactSpan()
    {
        // 0 W at 0 s rising by 100 W a second: the mean over 1.25-2.75 s is the value at 2 s.
        var power = new DevicePower(Enumerable.Range(0, 5).Select(i => Sample(i, i * 100)));

        Assert.Equal(200, power.Average(At(1.25), At(2.75))!.Value, 3);
        Assert.Equal(150, power.Average(At(1.4), At(1.6))!.Value, 3); // a span between two samples
        Assert.Equal(200, power.Average(At(0), At(4))!.Value, 6);
    }

    [Fact]
    public void Average_CountsCoastingAndWeighsByTime()
    {
        // 300 W for 4 s and 0 W for 4 s, with the zero part sampled every 2 seconds.
        var power = new DevicePower([Sample(8, 0), Sample(6, 0), Sample(4.001, 0), Sample(4, 300), Sample(3, 300), Sample(2, 300), Sample(1, 300), Sample(0, 300)]);

        Assert.Equal(150, power.Average(At(0), At(8))!.Value, 1);
    }

    [Fact]
    public void Average_IsMissingWithoutEnoughPower()
    {
        var samples = Enumerable.Range(0, 61).Where(i => i is < 20 or > 40).Select(i => Sample(i, 200)).ToList();
        var power = new DevicePower([.. samples, Sample(30, null)]);

        Assert.Null(DevicePower.None.Average(At(0), At(10)));
        Assert.Null(new DevicePower([Sample(0, null), Sample(1, null)]).Average(At(0), At(1)));
        Assert.Null(power.Average(At(0), At(60))); // a third missing
        Assert.Null(power.Average(At(22), At(38))); // inside the gap
        Assert.Null(power.Average(At(100), At(120))); // after the recording
        Assert.Null(power.Average(At(5), At(5)));
        Assert.Equal(200, power.Average(At(0), At(23))!.Value, 6); // under a fifth missing
        Assert.Equal(200, power.Average(At(-0.9), At(2))!.Value, 6); // the first sample comes just after the start
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Passings_ShowPowerOnlyWhenTheDeviceRecordedIt(bool recorded)
    {
        var entry = new RiderSessionEntryDTO(Guid.NewGuid(), Guid.NewGuid(), At(0), At(20), TimeSpan.FromSeconds(20), 12.5, 250, true, null);
        RiderSessionSampleDTO[] samples =
        [
            new(At(0), At(10), TimeSpan.FromSeconds(10), 125, 12.5),
            new(At(10), At(20), TimeSpan.FromSeconds(10), 125, 12.5)
        ];
        // Power for the first passing pair only: the second shows a dash.
        var power = new DevicePower(Enumerable.Range(0, 11).Select(i => Sample(i, recorded ? 321 : null)));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => System.Net.WebUtility.HtmlDecode(
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<EntryPassingsView>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(EntryPassingsView.Entry)] = entry,
                    [nameof(EntryPassingsView.Samples)] = samples,
                    [nameof(EntryPassingsView.Power)] = power
                })))).ToHtmlString()));

        Assert.Contains("data-table=\"passings\"", html);
        Assert.Equal(recorded, html.Contains("data-column=\"power\""));
        Assert.Equal(recorded, html.Contains(">321 W<"));
        Assert.Equal(recorded, html.Contains(">-</td>"));
    }

    private static DateTimeOffset At(double seconds) => Start.AddSeconds(seconds);

    private static DeviceSampleDTO Sample(double second, int? watts) => new(At(second), null, null, null, watts, null);
}
