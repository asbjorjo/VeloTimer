using System.ComponentModel.DataAnnotations;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Service.Live;

/// <summary>Live rider feed settings (docs/live-rider-feed-plan.md), shared by the recompute worker and the API.</summary>
public sealed class RiderLiveOptions
{
    public const string Section = "Statistics:Live";

    /// <summary>
    /// A session is live while its last passing is less than this old. Keep it equal to
    /// <c>Statistics:Recompute:SessionGap</c>: after the gap the next passing starts a new session anyway.
    /// </summary>
    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan SessionGap { get; set; } = SessionBuilder.DefaultSessionGap;

    /// <summary>The recompute worker only sends hints for sessions that ended at most this long ago, so a history
    /// recompute or a replay of old data does not flood open streams.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "7.00:00:00")]
    public TimeSpan HintWindow { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Interval of the stream's heartbeat event, which also keeps proxies from closing an idle stream.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>A stream re-reads the live session at least this often, in case a hint was lost.</summary>
    [Range(typeof(TimeSpan), "00:00:05", "00:30:00")]
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Hints arriving within this delay of each other are handled with one re-read.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:00:10")]
    public TimeSpan CoalesceDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>A stream ends after this long; clients reconnect.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan MaxStreamDuration { get; set; } = TimeSpan.FromHours(4);

    /// <summary>Concurrent streams per user on one API replica; more are refused with 429.</summary>
    [Range(1, 100)]
    public int MaxStreamsPerUser { get; set; } = 3;

    /// <summary>Concurrent coach streams (one rider or a squad) per user on one API replica; more are refused with 429.</summary>
    [Range(1, 100)]
    public int MaxCoachStreamsPerUser { get; set; } = 10;

    /// <summary>Coach streams re-check the caller's <c>rider.view</c> grants this often and end when one is gone.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan GrantRecheckInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Riders one squad stream may follow.</summary>
    public const int MaxSquadRiders = 20;
}
