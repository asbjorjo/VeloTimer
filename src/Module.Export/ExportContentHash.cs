using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// A fingerprint of the session data an activity file is built from, so a later recompute can tell an export is out of
/// date. It covers what changes the file: the sport, and each sample's times, distance, lap length, layout and course
/// points. Fingerprints are <see cref="Prefix"/> plus 62 hex characters (64 in all, the stored column's length);
/// exports from before carry the samples-only hash (64 hex characters), which <see cref="Matches"/> still reads.
/// </summary>
public static class ExportContentHash
{
    public const string Prefix = "v2";

    public static string Of(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples)
    {
        var text = new StringBuilder(session.Sport).Append('|');
        foreach (var sample in samples.Samples)
            text.Append(sample.TimeStart.UtcTicks).Append(',').Append(sample.TimeEnd.UtcTicks).Append(',')
                .Append(sample.DistanceMetres.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(sample.ClosedLoopDistanceMetres?.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(sample.CourseLayoutId?.ToString("N")).Append(',')
                .Append(sample.CoursePointStartId?.ToString("N")).Append(',')
                .Append(sample.CoursePointEndId?.ToString("N")).Append(';');
        return Prefix + Hash(text)[..62];
    }

    /// <summary>Whether <paramref name="stored"/> still describes the session, whichever fingerprint it is.</summary>
    public static bool Matches(string? stored, RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples) =>
        stored is not null && (stored.StartsWith(Prefix, StringComparison.Ordinal)
            ? stored == Of(session, samples)
            : stored == SamplesOnly(samples));

    /// <summary>The fingerprint exports carried before the sport and course fields were added.</summary>
    public static string SamplesOnly(RiderSessionSamplesDTO samples)
    {
        var text = new StringBuilder();
        foreach (var sample in samples.Samples)
            text.Append(sample.TimeStart.UtcTicks).Append(',').Append(sample.TimeEnd.UtcTicks).Append(',')
                .Append(sample.DistanceMetres.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return Hash(text);
    }

    private static string Hash(StringBuilder text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
}
