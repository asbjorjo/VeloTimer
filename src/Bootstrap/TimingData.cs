using VeloTime.Module.Timing.Model;

public static class TimingData
{
    // New instances on every read: EF tracks and fills in the entities it is given, so shared
    // static ones would carry one database's ids and relations into the next seeding.
    // Seeded agents are Active: they run with a connection string, not enrollment (docs/agent-onboarding-plan.md).
    public static Installation Installation => new Installation { AgentId = "x2-sola-dev", TimingSystem = TimingSystem.MyLaps_X2, AgentStatus = AgentStatus.Active };
    /// <summary>The VeloTimer v1 migration agent (AppHost <c>agent-legacy</c>); Timing refuses agents nobody registered.</summary>
    public static Installation LegacyInstallation => new Installation
    {
        AgentId = "velotimer-v1", TimingSystem = TimingSystem.MyLaps_X2, AgentStatus = AgentStatus.Active,
        Description = "VeloTimer v1 migration"
    };
    /// <summary>The dev long track skating oval's P3 decoder; the dummy agent drives it with <c>Dummy:Profile=Skating</c>.</summary>
    public static Installation OvalInstallation => new Installation
    {
        AgentId = "p3-oval-dev", TimingSystem = TimingSystem.MyLaps_P3, AgentStatus = AgentStatus.Active,
        Description = "Dev ice oval (dummy agent, skating profile)"
    };
    /// <summary>Four loops 100 m apart on the 400 m oval; the system IDs are the skating dummy's loop IDs.</summary>
    public static List<TimingPoint> OvalTimingPoints => new List<TimingPoint>
    {
        new TimingPoint{ Description = "Finish", SystemId = "oval-0" },
        new TimingPoint{ Description = "100m", SystemId = "oval-1" },
        new TimingPoint{ Description = "200m", SystemId = "oval-2" },
        new TimingPoint{ Description = "300m", SystemId = "oval-3" }
    };
    public static List<TimingPoint> timingPoints => new List<TimingPoint>
    {
        new TimingPoint{ Description = "Finish", SystemId = "0" },
        new TimingPoint{ Description = "200m", SystemId = "1" },
        new TimingPoint{ Description = "100m", SystemId = "2" },
        new TimingPoint{ Description = "Red", SystemId = "3" },
        new TimingPoint{ Description = "Green", SystemId = "4" }
    };
}
