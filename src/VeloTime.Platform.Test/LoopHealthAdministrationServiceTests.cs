using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

public sealed class LoopHealthAdministrationServiceTests
{
    [Fact]
    public async Task Series_MapsEveryGeneratedFieldToTheTimingContract()
    {
        var start = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var pointId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, arguments) => method.Name switch
        {
            nameof(ITimingClient.GetLoopHealthSeriesAsync) => new LoopHealthSeries
            {
                InstallationId = (Guid)arguments[0]!, From = start, To = start.AddHours(1), BucketSeconds = 300,
                Loops =
                [
                    new LoopHealthLoopSeries
                    {
                        TimingPointId = pointId, LoopId = "finish", Description = "Finish",
                        Buckets =
                        [
                            new LoopHealthBucket
                            {
                                Start = start, StatusSamples = 60, NoiseMin = 1, NoiseMean = 2.5, NoiseMax = 4, TemperatureMin = 300,
                                TemperatureMean = 301, TemperatureMax = 302, VoltageMean = 12, LoopTriggers = 7, SyncSamples = 60,
                                UnsynchronisedSamples = 1, Passings = 10, LowStrengthPassings = 2, LowHitsPassings = 3, LowBatteryPassings = 1,
                                Transponders = 4, LowStrengthTransponders = 1, LowHitsTransponders = 2, MeanStrength = 80, P10Strength = 40,
                                MeanHits = 30, SignalToNoise = 32
                            }
                        ]
                    }
                ]
            },
            _ => throw new NotSupportedException(method.Name)
        });

        var series = await new LoopHealthAdministrationService(timing).GetSeriesAsync(installationId, start, start.AddHours(1), "auto", [pointId]);

        Assert.Equal((installationId, 300), (series.InstallationId, series.BucketSeconds));
        var loop = Assert.Single(series.Loops);
        Assert.Equal((pointId, "finish", "Finish"), (loop.TimingPointId, loop.LoopId, loop.Description));
        Assert.Equal(new VeloTime.Module.Timing.Interface.Data.LoopHealthBucket(start, 60, 1, 2.5, 4, 300, 301, 302, null, 12, null, 7, 60, 1,
            10, 2, 3, 1, 4, 1, 2, 80, 40, 30, 32), Assert.Single(loop.Buckets));
    }
}
