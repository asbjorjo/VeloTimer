using System.Reflection;
using VeloTime.Module.Statistics;
using VeloTime.Module.Statistics.Api;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Api.Live;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddModuleAuthentication();
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<ICoursePointReferences, CoursePointReferences>(client =>
    client.BaseAddress = new Uri("https+http://module-facilities-api"));
builder.Services.AddHttpClient<ICourseLayoutReferences, CourseLayoutReferences>(client =>
    client.BaseAddress = new Uri("https+http://module-facilities-api"));
builder.Services.AddHttpClient<IPublicCoursePointNames, PublicCoursePointNames>(client =>
    client.BaseAddress = new Uri("https+http://module-facilities-api"));
builder.Services.AddScoped<PublicStatisticsDiscovery>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Statistics.Read", policy => policy.RequireAuthenticatedUser());

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});

builder.AddModuleStatistics();
if (!builder.Services.Any(service => service.ServiceType == typeof(TimeProvider)))
    builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RiderLiveBroker>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<RiderLiveBroker>());

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapStatisticsEndpoints();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "VeloTime API V1");
    });
}

app.UseHttpsRedirection();

app.UseModuleStatistics();

app.Run();

public partial class Program;
