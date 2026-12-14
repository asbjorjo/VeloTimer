using Microsoft.Extensions.Diagnostics.HealthChecks;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Api;
using VeloTime.Module.Export.Api.Endpoints;
using VeloTime.Module.Export.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
// The Strava webhook path holds its key, and hosting diagnostics put the raw path in request-start logs and in the
// request log scope (RequestPath) of every log written during a request: off whatever the config says. Logs still
// correlate with traces through TraceId/SpanId.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
builder.AddExportApi();
builder.AddModuleExport();
builder.AddExportAutoExport();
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
