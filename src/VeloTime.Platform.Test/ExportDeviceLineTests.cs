using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The device line of the Strava description the session page writes for a manual send matches the one Export
/// writes itself (api/export-contract.md "Device data").</summary>
public sealed class ExportDeviceLineTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    public static TheoryData<string, bool, bool, bool, string?[]> Lines => new()
    {
        { "en-US", true, true, true, ["Garmin Fenix 8"] },
        { "nb-NO", true, true, true, ["Garmin Fenix 8"] },
        { "en-US", true, false, false, ["Garmin Fenix 8", "garmin fenix 8 ", "Wahoo Elemnt"] },
        { "nb-NO", false, true, true, [null] },
        { "en-US", true, true, false, [null, "  "] },
        { "nb-NO", true, false, true, ["Polar H10"] },
        { "en-US", false, false, false, ["Garmin Fenix 8"] },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void TheSessionPageLineMatchesExportsOwn(string culture, bool heartRate, bool power, bool cadence, string?[] names)
    {
        var device = new SessionDeviceDataDTO(
            names.Select((name, i) => new DeviceRecordingDTO(Guid.NewGuid(), DeviceRecordingSources.Upload, name, Start, Start.AddSeconds(160),
                Start.AddDays(1).AddMinutes(i), true)).ToList(),
            [new(Start.AddSeconds(10.37), 125, 12.5, heartRate ? 150 : null, power ? 300 : null, cadence ? 95 : null)],
            []);
        var settings = new ExportTextSettings(culture.StartsWith("nb") ? "nb" : "en", culture, "m", "km/h");
        var without = ExportActivityText.Build(Summary(), Samples(), "Arena", settings).Description.Split('\n');
        var with = ExportActivityText.Build(Summary(), Samples(), "Arena", settings, device).Description.Split('\n');
        var expected = with.Except(without).SingleOrDefault();
        Assert.Equal(heartRate || power || cadence, expected is not null);
        if (expected is not null) Assert.Equal(with[^3], expected); // just before the blank line and "Timed by VeloTime"

        var services = new ServiceCollection().AddLogging().AddLocalization(options => options.ResourcesPath = "Resources");
        using var provider = services.BuildServiceProvider();
        var localizer = provider.GetRequiredService<IStringLocalizer<VeloTime.WebUI.Mud.Client.SharedResource>>();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(expected, ExportDeviceLine.Format(device, localizer));
            Assert.Null(ExportDeviceLine.Format(new SessionDeviceDataDTO([], device.Samples, []), localizer));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static RiderSessionSummaryDTO Summary() =>
        new(Guid.NewGuid(), Guid.NewGuid(), Start, Start.AddSeconds(160), TimeSpan.FromSeconds(160), TimeSpan.FromSeconds(160), 2000, 12.5, 12.5, 0, []);

    private static RiderSessionSamplesDTO Samples() => new(Enumerable.Range(1, 8)
        .Select(i => new RiderSessionSampleDTO(Start.AddSeconds(20 * (i - 1)), Start.AddSeconds(20 * i), TimeSpan.FromSeconds(20), 250, 12.5))
        .ToList(), Truncated: false);
}
