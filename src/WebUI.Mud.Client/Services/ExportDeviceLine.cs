using Microsoft.Extensions.Localization;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The device line of a Strava description (api/export-contract.md "Device data"): "Heart rate and power: Garmin Fenix 8".
/// It matches the line Export writes itself (Module.Export ExportActivityText): the channels the device samples have, the
/// first as written and the rest in lower case, then the recordings' distinct device names. Null without recordings or
/// without any of those channels.
/// </summary>
public static class ExportDeviceLine
{
    public static string? Format(SessionDeviceDataDTO? device, IStringLocalizer localizer)
    {
        if (device is not { Recordings.Count: > 0 }) return null;
        var channels = new List<string>();
        if (device.Samples.Any(s => s.HeartRate is not null)) channels.Add(localizer["ExportDeviceHeartRate"]);
        if (device.Samples.Any(s => s.Power is not null)) channels.Add(localizer["ExportDevicePower"]);
        if (device.Samples.Any(s => s.Cadence is not null)) channels.Add(localizer["ExportDeviceCadence"]);
        if (channels.Count == 0) return null;
        var named = channels.Select((channel, index) => index == 0 ? channel : channel.ToLowerInvariant()).ToList();
        var list = named.Count == 1 ? named[0] : $"{string.Join(", ", named[..^1])} {localizer["ExportDeviceAnd"]} {named[^1]}";
        var names = device.Recordings.Select(r => r.DeviceName?.Trim()).Where(n => !string.IsNullOrEmpty(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return $"{list}: {(names.Count > 0 ? string.Join(", ", names) : localizer["ExportDeviceUnnamed"].Value)}";
    }
}
