using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using VeloTime.Module.Displays;
using VeloTime.Module.Displays.Api;
using VeloTime.Module.Displays.Api.Endpoints;
using VeloTime.Module.Displays.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddDisplaysApi();
builder.AddModuleDisplays();
VeloTime.Module.Common.AdministrationReferences.AddServices(builder.Services);
builder.Services.AddHealthChecks()
    .AddCheck<DisplaysDatabaseHealthCheck>("displays-storage", tags: ["ready"]);

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
if (!app.Environment.IsDevelopment())
{
    app.MapHealthChecks("/health");
    app.MapHealthChecks("/alive", new HealthCheckOptions { Predicate = c => c.Tags.Contains("live") });
}
app.MapDisplayEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "VeloTime Displays API V1"));
}
app.UseHttpsRedirection();
app.Run();

public partial class Program;

internal sealed class DisplaysDatabaseHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DisplaysDbContext>();
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Displays storage unavailable.");
    }
}
