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

    [Fact]
    public void Sprint_HasThePeakFromTheLeadInAndThePowerOfEachPart()
    {
        // Lead-in 0-20 s at 300 W with the jump at 18 s, entry 20-24 s at 800 W, then 100 m at 700 W and 100 m at 500 W.
        int Watts(int i) => i == 18 ? 1100 : i < 20 ? 300 : i <= 24 ? 800 : i <= 30 ? 700 : 500;
        var power = new DevicePower(Enumerable.Range(0, 60).Select(i => new DeviceSampleDTO(At(i), null, null, null, i > 40 ? 2000 : Watts(i), 80 + i)));

        var sprint = SprintPower.For(Sprint(), Breakdown(), power)!;

        Assert.Equal((1100, 98, 116), (sprint.Peak, sprint.CadenceAtPeak, sprint.MaxCadence)); // nothing after the finish
        Assert.Equal(300 + 800 / 20.0 + 250 / 20.0, sprint.LeadIn!.Value, 1); // half a second of the rise to the entry's power
        Assert.Equal(800, sprint.Entry!.Value, 1);
        Assert.Equal(700, sprint.FirstPart!.Value, 10d);
        Assert.Equal(500, sprint.FinalPart!.Value, 20d);
        Assert.Equal(1 - sprint.FinalPart.Value / sprint.FirstPart.Value, sprint.Fade!.Value, 9);
    }

    [Fact]
    public void Sprint_WithoutEntryStartsAtTheResultAndWithoutPowerIsNull()
    {
        var power = new DevicePower(Enumerable.Range(0, 60).Select(i => Sample(i, i < 24 ? 1500 : 600)));

        var sprint = SprintPower.For(Sprint(), Breakdown() with { Entry = null }, power)!;

        Assert.Equal(600, sprint.Peak); // the lead-in does not join the result without its entry
        Assert.Null(sprint.LeadIn);
        Assert.Null(sprint.Entry);
        Assert.Null(sprint.CadenceAtPeak);
        Assert.Null(sprint.MaxCadence);
        Assert.Null(SprintPower.For(Sprint(), Breakdown(), DevicePower.None));
        // Half the sprint missing: its peak may be in the gap.
        Assert.Null(SprintPower.For(Sprint(), Breakdown(), new DevicePower(Enumerable.Range(0, 12).Select(i => Sample(i, 900))))?.Peak);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SprintBreakdown_ShowsPowerAndGearOnlyWhenRecorded(bool recorded)
    {
        var power = recorded ? new SprintPower(1104, 83, 137, 310, 850, 780, 640) : null;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => System.Net.WebUtility.HtmlDecode(
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<SprintBreakdownView>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(SprintBreakdownView.Breakdown)] = Breakdown(),
                    [nameof(SprintBreakdownView.Power)] = power,
                    [nameof(SprintBreakdownView.DevelopmentMetres)] = recorded ? 7.39 : null
                })))).ToHtmlString()));

        Assert.Contains("data-part=\"first\"", html);
        Assert.Equal(recorded, html.Contains("1,104 W at 83 rpm"));
        Assert.Equal(recorded, html.Contains("780 W"));
        Assert.Equal(recorded, html.Contains("data-part=\"power-fade\""));
        Assert.Equal(recorded, html.Contains("137 rpm"));
        Assert.Equal(recorded, html.Contains("7.39 m · 92.6″"));
        Assert.Equal(recorded, html.Contains(" W"));
    }

    private static RiderSessionEntryDTO Sprint() => new(Guid.NewGuid(), Guid.NewGuid(), At(24), At(36), TimeSpan.FromSeconds(12), 200 / 12.0, 200, true, null);

    private static StatisticsSprintBreakdownDTO Breakdown()
    {
        StatisticsSprintSegmentDTO Part(double metres, double seconds) => new(Guid.NewGuid(), Guid.NewGuid(), metres, TimeSpan.FromSeconds(seconds), metres / seconds);
        return new(Part(250, 20), Part(50, 4), [], Part(100, 6), Part(100, 6), 0, TimeSpan.Zero);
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
