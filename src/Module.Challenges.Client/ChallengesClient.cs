using System.Text.Json;

namespace VeloTime.Module.Challenges.Client;

public partial class ChallengesClient
{
    static partial void UpdateJsonSerializerSettings(JsonSerializerOptions settings)
    {
        settings.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        settings.PropertyNameCaseInsensitive = true;
    }
}
