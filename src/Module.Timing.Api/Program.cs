using System.Reflection;
using VeloTime.Module.Common;
using VeloTime.Module.Timing;
using VeloTime.Module.Timing.Api;
using VeloTime.Module.Timing.Api.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddModuleAuthentication();
VeloTime.Module.Common.AdministrationReferences.AddServices(builder.Services);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(o => o.UseModuleConventions());
builder.Services.AddSingleton(TimeProvider.System);

builder.AddModuleTiming();
// Schema generation must not start outbox dispatch or connect to a message broker.
if (Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
    builder.AddOwnershipMessaging();
builder.Services.AddScoped<VeloTime.Module.Timing.Service.TransponderOwnershipService>();
builder.Services.AddScoped<VeloTime.Module.Timing.Service.TimingAdministrationService>();
// Reprocessing rejected passings records facts through the same path as the processor, writing to the shared outbox.
builder.Services.AddScoped<VeloTime.Module.Timing.Service.IAgentService, VeloTime.Module.Timing.Service.AgentService>();
builder.Services.AddScoped<VeloTime.Module.Timing.Service.RejectedPassingService>();
// Dead-letter review for operators (docs/guides/administration.md). The client connects on first use.
builder.Services.AddSingleton(services => new DeadLetterService(
    DeadLetterService.CreateClient(VeloTime.Module.Common.Azure.MessageBusConnection.From(builder.Configuration)),
    services.GetRequiredService<ILogger<DeadLetterService>>(), TimeProvider.System));
// Agent enrollment and Service Bus tokens (docs/agent-onboarding-plan.md, section 3).
builder.Services.AddSingleton<VeloTime.Module.Timing.Service.AgentTokenIssuer>();
builder.Services.AddAgentEndpointRateLimits(builder.Configuration);
// Pull-only agent registry logins (docs/agent-registry-access-plan.md): ARM calls with the API's Keycloak-brokered
// Azure identity. Without AgentRegistry settings or that identity the feature reports itself as not configured.
builder.AddAgentRegistryAccess();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapDefaultEndpoints();
app.MapTimingEndpoints();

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

app.UseModuleTiming();

app.Run();

public partial class Program;
