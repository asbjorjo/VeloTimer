using Microsoft.Extensions.Diagnostics.HealthChecks;
using VeloTime.Module.Conditions;
using VeloTime.Module.Conditions.Api;
using VeloTime.Module.Conditions.Api.Endpoints;
using VeloTime.Module.Conditions.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddConditionsApi();
builder.AddModuleConditions();
// Fetches MET forecasts for every facility that shows conditions (docs/atmospheric-conditions-plan.md, "Fetch worker").
builder.Services.AddHostedService<MetForecastWorker>();
builder.Services.AddHostedService<FrostWorker>();
// Readings from sensors at the track, forwarded by Timing (phase 4); only with a message bus.
builder.AddConditionsSensorReadings();
builder.Services.AddHealthChecks()
    .AddCheck<ConditionsDatabaseHealthCheck>("conditions-storage", tags: ["ready"]);

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapConditionsEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "VeloTime Conditions API V1"));
}
app.UseHttpsRedirection();
app.Run();

public partial class Program;

internal sealed class ConditionsDatabaseHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ConditionsDbContext>();
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Conditions storage unavailable.");
    }
}
