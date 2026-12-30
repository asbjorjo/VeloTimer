using System.Reflection;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics;
using VeloTime.Module.Statistics.Api;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Api.Live;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddModuleAuthentication();
// Personal access tokens (docs/live-rider-feed-plan.md): resolved through Access, accepted on the live endpoints only.
builder.Services.AddPersonalTokenAuthentication<HttpPersonalTokenResolver>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<ICoursePointReferences, CoursePointReferences>(client =>
    client.BaseAddress = new Uri("https+http://module-facilities-api"));
builder.Services.AddHttpClient<ICourseLayoutReferences, CourseLayoutReferences>(client =>
    client.BaseAddress = new Uri("https+http://module-facilities-api"));
builder.Services.AddHttpClient<IPublicCoursePointNames, PublicCoursePointNames>(client =>
    client.BaseAddress = new Uri("https+http://module-facilities-api"));
// Riding teams (api/team-efforts-contract.md): Access says who is in one.
builder.Services.AddHttpClient<IRidingTeamReader, RidingTeamReader>(client =>
    client.BaseAddress = new Uri("https+http://module-access-api"));
builder.Services.AddScoped<PublicStatisticsDiscovery>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<StatisticsKeyCache>();
// Facility subscriptions (docs/facility-subscription-plan.md): reads show only facilities with Website in effect.
builder.Services.AddFacilitiesClient();
builder.Services.AddFacilityVisibility();
builder.Services.AddScoped<FacilityGate>();
builder.Services.AddScoped<OfficialStartGate>();
// Each facility's lap comes from its active layout (docs/multi-sport-plan.md, phase 1): course histories are read through
// the configuration cache the recompute shares and evicts on change events.
builder.Services.AddScoped<IStatisticsConfigurationSource, FacilityCourseConfigurationSource>();
builder.Services.AddScoped<StatisticsConfigurationHistory>();
builder.Services.AddScoped<IFacilityCourseHistoryReader>(provider => provider.GetRequiredService<StatisticsConfigurationHistory>());
builder.Services.AddScoped<FacilityLaps>();
builder.Services.AddScoped<FacilitySports>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Statistics.Read", policy => policy.RequireAuthenticatedUser())
    .AddOutsideCallers();

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddStatisticsOpenApi();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});

builder.AddModuleStatistics();
// Device recording uploads and deletes announce closed sessions to Export (api/device-recording-contract.md). Schema
// generation must not start outbox dispatch or connect to a message broker.
if (Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
    builder.AddStatisticsEventMessaging();
if (!builder.Services.Any(service => service.ServiceType == typeof(TimeProvider)))
    builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FacilityLiveFeeds>();
builder.Services.AddSingleton<RiderLiveBroker>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<RiderLiveBroker>());

var app = builder.Build();

app.UseAuthentication();
app.UsePersonalTokenScopes();
app.UseAuthorization();
// The device upload route answers its coded 413 even when the body is over the framework's limits.
app.UseDeviceUploadLimit();
app.MapDefaultEndpoints();
app.MapStatisticsEndpoints();

// API docs: always on in Development; elsewhere only when OpenApi:Enabled is true (the dev cluster). They live under
// /api/statistics so the gateway route that already serves the API also serves them.
if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
    app.MapStatisticsApiDocs();

app.UseHttpsRedirection();

app.UseModuleStatistics();

app.Run();

public partial class Program;
