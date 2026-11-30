using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VeloTime.WebUI.Mud.Client.About;

/// <summary>Who a release note is mainly for. Everyone sees every note; the label helps readers skip what is not theirs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReleaseNoteAudience>))]
public enum ReleaseNoteAudience
{
    [JsonStringEnumMemberName("everyone")] Everyone,
    [JsonStringEnumMemberName("riders")] Riders,
    [JsonStringEnumMemberName("coaches")] Coaches,
    [JsonStringEnumMemberName("admins")] Admins
}

/// <summary>Text in English and Norwegian Bokmål, the two languages of the app.</summary>
public record ReleaseNoteText(
    [property: JsonPropertyName("en")] string English,
    [property: JsonPropertyName("nb")] string NorwegianBokmal)
{
    /// <summary>Norwegian for any Norwegian UI culture, English otherwise.</summary>
    public string For(CultureInfo culture) => culture.TwoLetterISOLanguageName is "nb" or "no" or "nn"
        ? NorwegianBokmal
        : English;
}

/// <summary>One change, in a sentence or two of plain language.</summary>
public sealed record ReleaseNoteItem(ReleaseNoteAudience Audience, string English, string NorwegianBokmal)
    : ReleaseNoteText(English, NorwegianBokmal);

/// <summary>The changes that reached users on one day.</summary>
public sealed record ReleaseNote(DateOnly Date, ReleaseNoteText Title, IReadOnlyList<ReleaseNoteItem> Items);

/// <summary>
/// The user-facing "What's new" list on the About page, read from the embedded <c>ReleaseNotes.json</c>.
/// It is written by hand for riders, coaches and facility admins; CHANGELOG.md stays the developer record.
/// </summary>
public static class ReleaseNotes
{
    private const string ResourceName = "VeloTime.WebUI.Mud.Client.About.ReleaseNotes.json";

    private static readonly Lazy<IReadOnlyList<ReleaseNote>> Releases = new(Load);

    /// <summary>All releases, newest first.</summary>
    public static IReadOnlyList<ReleaseNote> All => Releases.Value;

    public static IReadOnlyList<ReleaseNote> Parse(Stream json)
    {
        var document = JsonSerializer.Deserialize(json, ReleaseNotesJsonContext.Default.ReleaseNotesDocument)
            ?? throw new InvalidDataException("ReleaseNotes.json is empty.");
        return [.. document.Releases.OrderByDescending(release => release.Date)];
    }

    private static IReadOnlyList<ReleaseNote> Load()
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        return Parse(stream);
    }
}

internal sealed record ReleaseNotesDocument(IReadOnlyList<ReleaseNote> Releases);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ReleaseNotesDocument))]
internal sealed partial class ReleaseNotesJsonContext : JsonSerializerContext;
