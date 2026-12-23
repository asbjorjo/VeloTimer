namespace VeloTime.Module.Timing.Model;

/// <summary>The decoder system or sensors an installation runs. Descriptive only: it plays no part in resolving transponders.</summary>
public enum TimingSystem
{
    Unknown = 0,
    MyLaps_X2 = 1,
    MyLaps_P3 = 2,
    /// <summary>Temperature, humidity and pressure sensors (agent type <c>Atmos</c>); no passings or loops.</summary>
    AtmosphericSensor = 3
}
