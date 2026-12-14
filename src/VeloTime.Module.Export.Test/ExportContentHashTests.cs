using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

public class ExportContentHashTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 17, 0, 0, TimeSpan.Zero);

    private static (RiderSessionSummaryDTO, RiderSessionSamplesDTO) Session(string sport = "TrackCycling", double? loop = 250)
    {
        var samples = new RiderSessionSamplesDTO([new(Start, Start.AddSeconds(18), TimeSpan.FromSeconds(18), 250, 250 / 18.0, loop)], false);
        return (new(Guid.NewGuid(), Guid.NewGuid(), Start, Start.AddSeconds(18), TimeSpan.FromSeconds(18), TimeSpan.FromSeconds(18), 250,
            250 / 18.0, 250 / 18.0, 1, [], sport), samples);
    }

    [Fact]
    public void The_fingerprint_fits_the_column_and_follows_sport_and_lap_length()
    {
        var (session, samples) = Session();
        var hash = ExportContentHash.Of(session, samples);
        Assert.Matches("^v2[0-9a-f]{62}$", hash);
        Assert.True(ExportContentHash.Matches(hash, session, samples));

        var (skating, _) = Session("ShortTrackSkating");
        Assert.False(ExportContentHash.Matches(hash, skating, samples));
        var (_, otherLap) = Session(loop: 200);
        Assert.False(ExportContentHash.Matches(hash, session, otherLap));
    }

    [Fact]
    public void Exports_with_the_older_samples_only_hash_still_match()
    {
        var (session, samples) = Session();
        var legacy = ExportContentHash.SamplesOnly(samples);
        Assert.Matches("^[0-9a-f]{64}$", legacy);
        Assert.True(ExportContentHash.Matches(legacy, session, samples));
        Assert.False(ExportContentHash.Matches(legacy, session, Session(loop: null).Item2 with
        {
            Samples = [samples.Samples[0] with { DistanceMetres = 251 }]
        }));
    }
}
