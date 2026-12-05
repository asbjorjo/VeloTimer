using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.Module.Notifications.Api.Test;

public sealed class NotificationRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly NotificationContentDTO Content = new(new("Title", "Body"), new("Tittel", "Innhold"));

    [Fact]
    public void ValidNoticeHasNoErrors() =>
        Assert.Empty(NotificationRules.Validate(Content, NotificationSeverity.Info, new(NotificationAudienceKind.Everyone), Start, Start.AddHours(1)));

    [Fact]
    public void ErrorsAreKeyedByFieldPath()
    {
        var content = new NotificationContentDTO(new(" ", new string('x', NotificationLimits.MaximumBodyLength + 1)), new("Tittel", ""));
        var errors = NotificationRules.Validate(content, (NotificationSeverity)9,
            new(NotificationAudienceKind.User, Role: "x", RecipientIssuer: "iss"), Start, Start);

        Assert.Equal([NotificationRules.Required], errors["content.english.title"]);
        Assert.Equal([NotificationRules.TooLong], errors["content.english.body"]);
        Assert.Equal([NotificationRules.Required], errors["content.norwegianBokmal.body"]);
        Assert.Equal([NotificationRules.Invalid], errors["severity"]);
        Assert.Equal([NotificationRules.NotAllowed], errors["audience.role"]);
        Assert.Equal([NotificationRules.Required], errors["audience.recipientSubject"]);
        Assert.Equal([NotificationRules.EndBeforeStart], errors["endsAtUtc"]);
        Assert.False(errors.ContainsKey("content.norwegianBokmal.title"));
    }

    [Theory]
    [InlineData("facility-admin", null)]
    [InlineData("coach", null)]
    [InlineData("velotime-admin", NotificationRules.Invalid)]
    [InlineData("Coach", NotificationRules.Invalid)]
    [InlineData(" ", NotificationRules.Required)]
    public void RoleAudienceMustNameACatalogueRole(string role, string? expected)
    {
        var errors = NotificationRules.Validate(Content, NotificationSeverity.Info, new(NotificationAudienceKind.Role, Role: role), Start, null);
        if (expected is null) Assert.False(errors.ContainsKey("audience.role"));
        else Assert.Equal([expected], errors["audience.role"]);
    }

    [Theory]
    [InlineData(NotificationSeverity.Info, new[] { NotificationHideOption.Good })]
    [InlineData(NotificationSeverity.Warning, new[] { NotificationHideOption.Good, NotificationHideOption.Day })]
    [InlineData(NotificationSeverity.Error, new[] { NotificationHideOption.Session })]
    public void HideOptionsFollowSeverity(NotificationSeverity severity, NotificationHideOption[] expected) =>
        Assert.Equal(expected, NotificationHideOptions.For(severity));

    [Fact]
    public void AFacilityNoticeNeedsAFacilityRoleAndAFacility()
    {
        var facility = Guid.NewGuid();
        Assert.Empty(NotificationRules.Validate(Content, NotificationSeverity.Info, new(NotificationAudienceKind.Role, Role: "facility-admin"),
            Start, null, facility));
        Assert.Equal([NotificationRules.NotAllowed], NotificationRules.Validate(Content, NotificationSeverity.Info,
            new(NotificationAudienceKind.Role, Role: "platform-admin"), Start, null, facility)["audience.role"]);
        Assert.Equal([NotificationRules.Invalid], NotificationRules.Validate(Content, NotificationSeverity.Info,
            new(NotificationAudienceKind.Everyone), Start, null, Guid.Empty)["facilityId"]);
        // A global notice may still address a facility role (its holders at any facility).
        Assert.Empty(NotificationRules.Validate(Content, NotificationSeverity.Info, new(NotificationAudienceKind.Role, Role: "facility-admin"),
            Start, null));
    }
}
