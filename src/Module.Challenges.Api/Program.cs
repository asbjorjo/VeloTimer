using Microsoft.Extensions.Diagnostics.HealthChecks;
using VeloTime.Module.Challenges;
using VeloTime.Module.Challenges.Api;
using VeloTime.Module.Challenges.Api.Endpoints;
using VeloTime.Module.Challenges.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddChallengesApi();
builder.AddModuleChallenges();
builder.Services.AddHealthChecks()
    .AddCheck<ChallengesDatabaseHealthCheck>("challenges-storage", tags: ["ready"]);

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapChallengeAdministrationEndpoints();
app.MapRiderChallengeEndpoints();
app.MapScreenChallengeEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "VeloTime Challenges API V1"));
}
app.UseHttpsRedirection();
app.Run();

public partial class Program;

internal sealed class ChallengesDatabaseHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ChallengesDbContext>();
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Challenges storage unavailable.");
    }
}
