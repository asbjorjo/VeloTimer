using Microsoft.Extensions.Diagnostics.HealthChecks;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Api;
using VeloTime.Module.Export.Api.Endpoints;
using VeloTime.Module.Export.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
// Request-start logs carry the full URL, and the Strava webhook path holds its key: keep them off whatever the config says.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.AddExportApi();
builder.AddModuleExport();
builder.Services.AddHealthChecks()
    .AddCheck<ExportDatabaseHealthCheck>("export-storage", tags: ["ready"]);

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapExportEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "VeloTime Export API V1"));
}
app.UseHttpsRedirection();
app.Run();

public partial class Program;

internal sealed class ExportDatabaseHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ExportDbContext>();
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Export storage unavailable.");
    }
}
