using System.Reflection;
using VeloTime.Module.Facilities;
using VeloTime.Module.Facilities.Api;
using VeloTime.Module.Facilities.Api.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddModuleAuthentication();
VeloTime.Module.Common.AdministrationReferences.AddServices(builder.Services);

builder.Services.AddHttpForwarderWithServiceDiscovery();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddFacilitiesOpenApi();

builder.Services.AddOutputCache(options =>
{
    options.AddPolicy(FacilitiesOutputCache.PolicyName, policy =>
    {
        policy.Expire(FacilitiesOutputCache.Duration).Tag(FacilitiesOutputCache.Tag);
    });
});

builder.AddModuleFacilities();
builder.AddFacilitiesDataProtection();
// OpenAPI generation is not an enabled API host and must not dispatch events.
if (Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
    builder.AddCourseConfigMessaging();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapFacilitiesEndpoints();

// API docs: always on in Development; elsewhere only when OpenApi:Enabled is true (the dev cluster). They live under
// /api/facilities so the gateway route that serves the app-facing reads also serves them.
if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
    app.MapFacilitiesApiDocs();

app.UseHttpsRedirection();

app.UseModuleFacilities();

app.UseOutputCache();

app.Run();

public partial class Program;
