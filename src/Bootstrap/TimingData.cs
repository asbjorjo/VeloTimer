using VeloTime.Module.Timing.Model;

public static class TimingData
{
    // New instances on every read: EF tracks and fills in the entities it is given, so shared
    // static ones would carry one database's ids and relations into the next seeding.
    public static Installation Installation => new Installation { AgentId = "x2-sola-dev" , TimingSystem = TimingSystem.MyLaps_X2 };
    public static List<TimingPoint> timingPoints => new List<TimingPoint>
    {
        new TimingPoint{ Description = "Finish", SystemId = "0" },
        new TimingPoint{ Description = "200m", SystemId = "1" },
        new TimingPoint{ Description = "100m", SystemId = "2" },
        new TimingPoint{ Description = "Red", SystemId = "3" },
        new TimingPoint{ Description = "Green", SystemId = "4" }
    };
}
