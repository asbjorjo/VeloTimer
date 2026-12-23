namespace VeloTime.WebUI.Mud.Client.Components;

/// <summary>
/// The systems an installation can run, as the installation form offers them, each with the agent type that serves it.
/// The agent type picks the agent's image (<c>AGENT_TYPE</c>, <see cref="AgentDeployment"/>) and its settings form.
/// </summary>
public static class TimingSystems
{
    public const string Unknown = "Unknown";
    public const string AtmosphericSensor = "AtmosphericSensor";

    /// <summary>The values of Timing's <c>TimingSystem</c>, in form order.</summary>
    public static readonly IReadOnlyList<string> All = [Unknown, "MyLaps_X2", "MyLaps_P3", AtmosphericSensor];

    /// <summary>The agent types of the known systems.</summary>
    public static readonly IReadOnlyList<string> AgentTypes = All.Select(AgentType).OfType<string>().ToList();

    /// <summary>The agent type that serves <paramref name="system"/>, as the agent reports it; null when unknown.</summary>
    public static string? AgentType(string? system) => system switch
    {
        "MyLaps_X2" => "X2",
        "MyLaps_P3" => "P3",
        AtmosphericSensor => "Atmos",
        _ => null
    };

    /// <param name="localize">Looks up a resource key.</param>
    public static string Name(string system, Func<string, string> localize) => system switch
    {
        Unknown => localize("UnknownSystem"),
        "MyLaps_X2" => "MyLaps X2",
        "MyLaps_P3" => "MyLaps P3",
        AtmosphericSensor => localize("AtmosphericSensorSystem"),
        _ => system
    };
}
