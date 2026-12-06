using System.Text.Json;

namespace VeloTime.WebUI.Mud.Client.Components.Ui;

/// <summary>
/// A comparable snapshot of an editor's field values. Take one when the editor opens and compare it on close, so
/// closing asks before discarding only when something actually changed.
/// </summary>
public static class FormSnapshot
{
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    public static string Of(params object?[] values) => JsonSerializer.Serialize(values, Options);
}
