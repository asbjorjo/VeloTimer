namespace VeloTime.Module.Export.Service;

/// <summary>Auto-export (docs/session-export-plan.md, phase 3), section <c>Export:AutoExport</c>.</summary>
public sealed class AutoExportOptions
{
    public const string Section = "Export:AutoExport";

    /// <summary>
    /// This deployment receives session events and can read sessions from Statistics, so riders may turn auto-export on.
    /// Set by the Export API when the message bus is configured; riders' switches stay off otherwise.
    /// </summary>
    public bool Available { get; set; }

    /// <summary>How long after a session closes to look at it, so passings an agent delivers late still make it in.</summary>
    public TimeSpan SettleDelay { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long to wait between looks at due sessions when none is due.</summary>
    public TimeSpan Idle { get; set; } = TimeSpan.FromSeconds(30);
}
