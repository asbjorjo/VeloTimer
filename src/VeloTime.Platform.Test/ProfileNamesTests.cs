using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

/// <summary>The statistics display name rules shared by the Statistics API, the BFF and Account → Privacy.</summary>
public sealed class ProfileNamesTests
{
    [Theory]
    [InlineData("  Ada \t\n Lovelace  ", "Ada Lovelace")]
    [InlineData(null, "")]
    [InlineData("Ola", "Ola")]
    public void Normalize_TrimsAndCollapsesWhitespace(string? name, string expected) =>
        Assert.Equal(expected, ProfileNames.Normalize(name));

    [Theory]
    [InlineData("Ål", true)]
    [InlineData("  Jo  ", true)]
    [InlineData("1234567890123456789012345678901234567890", true)]
    [InlineData("12345678901234567890123456789012345678901", false)]
    [InlineData("J", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    [InlineData("Bad\u0007name", false)]
    [InlineData("Zero​width", false)]
    [InlineData("Rider 6f9619ff-8b86-d011-b42d-00cf4fc964ff", false)]
    [InlineData("Rider Ada", true)]
    public void IsValid_ChecksLengthCharactersAndPlaceholders(string? name, bool expected) =>
        Assert.Equal(expected, ProfileNames.IsValid(name));

    [Fact]
    public void Placeholder_IsTheProcessorsDefaultName()
    {
        var rider = Guid.NewGuid();
        Assert.Equal($"Rider {rider:D}", ProfileNames.Placeholder(rider));
        Assert.True(ProfileNames.IsPlaceholder(rider, $"Rider {rider:D}"));
        Assert.False(ProfileNames.IsPlaceholder(Guid.NewGuid(), $"Rider {rider:D}"));
    }
}
