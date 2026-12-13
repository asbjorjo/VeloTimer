using Microsoft.Extensions.Hosting;

namespace VeloTime.Platform.Test;

public sealed class SecretPathsTests
{
    [Theory]
    [InlineData("/webhooks/strava/s3cr3t", "/webhooks/strava/{key}")]
    [InlineData("/api/export/webhooks/strava/s3cr3t", "/api/export/webhooks/strava/{key}")]
    [InlineData("/Webhooks/Strava/s3cr3t/", "/Webhooks/Strava/{key}/")]
    public void Webhook_keys_are_redacted(string path, string expected) => Assert.Equal(expected, SecretPaths.Redact(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/me/sessions/abc")]
    [InlineData("/webhooks/strava/")]
    public void Other_paths_are_left_alone(string? path) => Assert.Null(SecretPaths.Redact(path));
}
