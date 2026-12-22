using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>
/// A fingerprint of the session data an activity file is built from, so a later recompute can tell an export is out of
/// date. It covers what changes the file: the sport, and each sample's times, distance, lap length, layout and course
/// points; with device recordings (api/export-contract.md "Device data") also each recording's id, upload time and whether
/// its speed was accepted, and the number of the session's device samples with the first and last sample time. Without recordings it is the same as before device data, so earlier exports still match. Fingerprints are <see cref="Prefix"/> plus 62 hex characters (64 in all, the stored column's length);
/// exports from before carry the samples-only hash (64 hex characters), which <see cref="Matches"/> still reads.
/// </summary>
public static class ExportContentHash
{
    public const string Prefix = "v2";

    public static string Of(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, SessionDeviceDataDTO? device = null)
    {
        var text = new StringBuilder(session.Sport).Append('|');
        foreach (var sample in samples.Samples)
            text.Append(sample.TimeStart.UtcTicks).Append(',').Append(sample.TimeEnd.UtcTicks).Append(',')
                .Append(sample.DistanceMetres.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(sample.ClosedLoopDistanceMetres?.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(sample.CourseLayoutId?.ToString("N")).Append(',')
                .Append(sample.CoursePointStartId?.ToString("N")).Append(',')
                .Append(sample.CoursePointEndId?.ToString("N")).Append(';');
        if (device is { Recordings.Count: > 0 })
        {
            text.Append("|device|");
            foreach (var recording in device.Recordings.OrderBy(r => r.Id))
                text.Append(recording.Id.ToString("N")).Append(',').Append(recording.UploadedAt.UtcTicks).Append(',')
                    .Append(recording.SpeedAvailable ? '1' : '0').Append(';');
            // A re-upload adds samples to an existing recording without changing its id or upload time; the session's
            // device samples (they carry no recording id) move with it.
            text.Append("|samples|").Append(device.Samples.Count);
            if (device.Samples.Count > 0)
                text.Append(',').Append(device.Samples.Min(s => s.Time).UtcTicks).Append(',').Append(device.Samples.Max(s => s.Time).UtcTicks);
        }
        return Prefix + Hash(text)[..62];
    }

    /// <summary>Whether <paramref name="stored"/> still describes the session, whichever fingerprint it is. A samples-only
    /// fingerprint is older than device recordings, so it no longer matches once the session has one.</summary>
    public static bool Matches(string? stored, RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, SessionDeviceDataDTO? device = null) =>
        stored is not null && (stored.StartsWith(Prefix, StringComparison.Ordinal)
            ? stored == Of(session, samples, device)
            : device is not { Recordings.Count: > 0 } && stored == SamplesOnly(samples));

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
