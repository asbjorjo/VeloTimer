using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>A hash of the samples an activity file is built from, so a later recompute can tell an export is out of date.</summary>
public static class ExportContentHash
{
    public static string Of(RiderSessionSamplesDTO samples)
    {
        var text = new StringBuilder();
        foreach (var sample in samples.Samples)
            text.Append(sample.TimeStart.UtcTicks).Append(',').Append(sample.TimeEnd.UtcTicks).Append(',')
                .Append(sample.DistanceMetres.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
