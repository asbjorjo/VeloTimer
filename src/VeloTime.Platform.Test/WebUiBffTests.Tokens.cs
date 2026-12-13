using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Access.Client;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>
/// Personal access tokens through the BFF (api/access-contract.md "Personal access tokens"): <c>/api/access/me/tokens</c>
/// lists, creates and revokes the signed-in user's own tokens with the user's token.
/// </summary>
public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task TokenRoutes_ListCreateAndRevokeTheCallersTokens()
    {
        var now = DateTimeOffset.UtcNow;
        var existing = new PersonalTokenDTO(Guid.NewGuid(), "Watch", [PersonalTokenScopes.LiveRead], now.AddDays(-2), null, now.AddHours(-1), null);
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((method, args) => method.Name switch
        {
            nameof(IAccessClient.ListMyPersonalTokensAsync) => new List<PersonalTokenDTO> { existing },
            nameof(IAccessClient.CreateMyPersonalTokenAsync) when ((CreatePersonalTokenRequest)args[0]!).Name == "Eleventh" =>
                throw new ApiException<ProblemDetails>("limit", 409, "", new Dictionary<string, IEnumerable<string>>(),
                    new ProblemDetails { Code = AccessProblemCodes.TokenLimit }, null),
            nameof(IAccessClient.CreateMyPersonalTokenAsync) => new PersonalTokenCreatedDTO(
                existing with { Id = Guid.NewGuid(), Name = ((CreatePersonalTokenRequest)args[0]!).Name }, "vt_pat_value"),
            nameof(IAccessClient.RevokeMyPersonalTokenAsync) => existing with { RevokedAt = now },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateCoachAppAsync(access: access);
        using var client = CreateClient(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/access/me/tokens")).StatusCode);
        await client.GetAsync("signin");
        var service = new AccessAdministrationHttpService(client);
        var calls = ((PlatformServiceTests.TestProxy)(object)access).Calls;

        using (var response = await client.GetAsync("api/access/me/tokens"))
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal([existing.Id], (await service.MyTokensAsync(CancellationToken.None)).Select(t => t.Id));

        var ends = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var created = await service.CreateTokenAsync(new CreatePersonalTokenRequest("Pacing app", ends), CancellationToken.None);
        Assert.Equal(("vt_pat_value", "Pacing app"), (created.Value, created.Token.Name));
        var request = (CreatePersonalTokenRequest)calls[^1].Arguments[0]!;
        Assert.Equal(("Pacing app", (DateTimeOffset?)ends), (request.Name, request.ExpiresAt));

        var limit = await Assert.ThrowsAsync<AccessUiException>(() =>
            service.CreateTokenAsync(new CreatePersonalTokenRequest("Eleventh"), CancellationToken.None));
        Assert.Equal((409, "TokenLimitReached"), (limit.Status, limit.ResourceKey));

        await service.RevokeTokenAsync(existing.Id, CancellationToken.None);
        Assert.Equal((nameof(IAccessClient.RevokeMyPersonalTokenAsync), (object?)existing.Id), (calls[^1].Method.Name, calls[^1].Arguments[0]));

        // Writes need the antiforgery token like every other BFF write.
        using var bare = CreateClient(app, antiforgery: false);
        await bare.GetAsync("signin");
        using var forged = await bare.PostAsJsonAsync("api/access/me/tokens", new CreatePersonalTokenRequest("Forged"));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var forgedDelete = await bare.DeleteAsync($"api/access/me/tokens/{existing.Id}");
        Assert.Equal(HttpStatusCode.BadRequest, forgedDelete.StatusCode);
    }
}
