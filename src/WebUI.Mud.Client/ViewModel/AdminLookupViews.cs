namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>A transponder choice shown to administrators by label, printed code, type and current owner.</summary>
/// <param name="Id">The transponder identifier, used only as the selected value.</param>
/// <param name="Label">The transponder label; may be empty.</param>
/// <param name="DisplayCode">The printed code (e.g. HT-24422), or the system ID when the type has none.</param>
/// <param name="Type">The transponder type name, e.g. MylapsProChip.</param>
/// <param name="OwnerName">The current owner's Statistics profile name, when there is one.</param>
public sealed record TransponderOption(Guid Id, string Label, string DisplayCode, string Type, string? OwnerName);

/// <summary>One page of transponder choices.</summary>
public sealed record TransponderOptionPage(IReadOnlyList<TransponderOption> Items, int TotalCount);

/// <summary>A user's Statistics profile name, or null when the user has no profile.</summary>
public sealed record UserNameOption(Guid UserId, string? Name);

/// <summary>Formats transponder choices for display.</summary>
public static class TransponderOptionText
{
    /// <summary>The label when set, otherwise the printed code.</summary>
    public static string Name(TransponderOption option) =>
        string.IsNullOrWhiteSpace(option.Label) ? option.DisplayCode : option.Label;

    /// <summary>Name, printed code and type, plus the current owner when known, e.g. "Red bike · HT-24422 · MYLAPS ProChip · Kari".</summary>
    public static string Full(TransponderOption option)
    {
        var parts = new List<string> { Name(option) };
        if (!string.IsNullOrWhiteSpace(option.Label) && !string.IsNullOrWhiteSpace(option.DisplayCode)) parts.Add(option.DisplayCode);
        if (VeloTime.WebUI.Mud.Client.Services.TransponderTypeNames.Display(option.Type) is { Length: > 0 } type) parts.Add(type);
        if (!string.IsNullOrWhiteSpace(option.OwnerName)) parts.Add(option.OwnerName);
        return string.Join(" · ", parts);
    }
}
