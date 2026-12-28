using Microsoft.Extensions.Hosting;

var builder = DistributedApplication.CreateBuilder(args);

if (builder.ExecutionContext.IsRunMode)
{
    var audience = builder.Configuration["OIDC_AUDIENCE"];
    if (audience is null && builder.Environment.IsDevelopment())
    {
        audience = "https://development.veloti.me";
        builder.Configuration["OIDC_AUDIENCE"] = audience;
    }

    if (string.IsNullOrWhiteSpace(audience)
        || audience != audience.Trim()
        || !Uri.TryCreate(audience, UriKind.Absolute, out var audienceUri)
        || (audienceUri.Scheme != Uri.UriSchemeHttps && audienceUri.Scheme != Uri.UriSchemeHttp)
        || !string.IsNullOrEmpty(audienceUri.UserInfo)
        || !string.IsNullOrEmpty(audienceUri.Query)
        || !string.IsNullOrEmpty(audienceUri.Fragment))
    {
        throw new InvalidOperationException("OIDC_AUDIENCE must be configured as an absolute HTTP(S) application base URL without credentials, query, or fragment.");
    }
}

var oidcAudience = builder.AddParameterFromConfiguration("oidc-audience", "OIDC_AUDIENCE")
    .WithDescription("Public application base URL used as the access-token audience.");

var migrate = true;
var seed = true;
IResourceBuilder<ProjectResource>? bootstrap = null;
IResourceBuilder<ProjectResource> facilitiesmigrator;
IResourceBuilder<ProjectResource> statisticsmigrator;
IResourceBuilder<ProjectResource> timingmigrator;
IResourceBuilder<ProjectResource> profilesmigrator;
IResourceBuilder<ProjectResource> notificationsmigrator;
IResourceBuilder<ProjectResource> displaysmigrator;
IResourceBuilder<ProjectResource> accessmigrator;
IResourceBuilder<ProjectResource> exportmigrator;
IResourceBuilder<ProjectResource> conditionsmigrator;
IResourceBuilder<ProjectResource> challengesmigrator;
IResourceBuilder<IResourceWithConnectionString> velotimedb;

var k8s = builder.AddKubernetesEnvironment("k8s");

var servicebusconnection = builder.AddConnectionString("MessageBus");
var statisticsprocsecret = builder.AddParameter("StatisticsProcessorSecret", secret: true);
var timingprocsecret = builder.AddParameter("TimingProcessorSecret", secret: true);
var exportapisecret = builder.AddParameter("ExportApiSecret", secret: true);
var challengesapisecret = builder.AddParameter("ChallengesApiSecret", secret: true);
var userdirectorysecret = builder.AddParameter("UserDirectorySecret", secret: true);

//var keycloakconnection = builder.AddConnectionString("keycloak", "https+http://keycloak/realms/velotime");

var keycloakadminuser = builder.AddParameter("KeycloakAdminUser");
var keycloakadminpassword = builder.AddParameter("KeycloakAdminPassword", secret: true);

var keycloak = builder.AddKeycloak("keycloak", 8888, keycloakadminuser, keycloakadminpassword)
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithEnvironment("STATISTICS_PROCESSOR_SECRET", statisticsprocsecret)
    .WithEnvironment("TIMING_PROCESSOR_SECRET", timingprocsecret)
    .WithEnvironment("EXPORT_API_SECRET", exportapisecret)
    .WithEnvironment("CHALLENGES_API_SECRET", challengesapisecret)
    .WithEnvironment("USER_DIRECTORY_SECRET", userdirectorysecret)
    .WithOtlpExporter();

// Facilities stores track outlines as PostGIS geography (docs/track-map-plan.md).
var postgres = builder.AddPostgres("postgres")
    .WithImage("postgis/postgis", "18-3.7")
    .WithDataVolume(name: "velotime_postgres_data")
    .WithOtlpExporter();

var keycloakdb = postgres.AddDatabase("keycloakdb");
velotimedb = postgres.AddDatabase("velotimedb");

var cache = builder
    .AddRedis("cache")
    .WithDataVolume(name: "velotime_redis_data")
    .WithPersistence();
keycloak
    .WithEnvironment("QUARKUS_HTTP_HTTP2", "false")
    .WithPostgres(keycloakdb);

if (builder.Environment.IsDevelopment())
{
    keycloak.WithRealmImport("../../config/keycloak/realms");
    // The VeloTime sign-in theme, assembled by building src/Keycloak.Theme (deployed Keycloak runs the velotime-keycloak image).
    keycloak.WithBindMount("../Keycloak.Theme/bin/themes/velotime", "/opt/keycloak/themes/velotime", isReadOnly: true);
    cache.WithRedisInsight();
    postgres.WithDbGate();
}

// App-owned authorization (docs/access-control-plan.md). Every module API and the frontend load the caller's
// permission snapshot from it; the shared cache holds those snapshots. No Service Bus and no client secret.
var accessapi = builder.AddProject<Projects.VeloTime_Module_Access_Api>("module-access-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);

var facilityapi = builder.AddProject<Projects.VeloTime_Module_Facilities_Api>("module-facilities-api")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(servicebusconnection)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
var statisticsapi = builder.AddProject<Projects.VeloTime_Module_Statistics_Api>("module-statistics-api")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(servicebusconnection)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
var timingapi = builder.AddProject<Projects.VeloTime_Module_Timing_Api>("module-timing-api")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(servicebusconnection)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
var profilesapi = builder.AddProject<Projects.VeloTime_Module_Profiles_Api>("module-profiles-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
var notificationsapi = builder.AddProject<Projects.VeloTime_Module_Notifications_Api>("module-notifications-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
// Info screens (docs/info-screens-plan.md). The cache holds composed panels and last seen; Statistics and
// Facilities are read anonymously for the composed content.
var displaysapi = builder.AddProject<Projects.VeloTime_Module_Displays_Api>("module-displays-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
// Atmospheric conditions (docs/atmospheric-conditions-plan.md). MET Norway's terms need a contact in the User-Agent:
// the fetcher stays off until the AppHost configuration has Conditions:Met:Contact (an e-mail or URL), e.g. in user
// secrets. The public reads then work from whatever has been fetched. Readings from sensors at the track (the dummy
// agent has one) come from the Timing processor over the message bus (velotime-timing, subscription conditions).
var conditionsapi = builder.AddProject<Projects.VeloTime_Module_Conditions_Api>("module-conditions-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(servicebusconnection)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WaitFor(velotimedb);
if (builder.Configuration["Conditions:Met:Contact"] is { Length: > 0 } metContact)
    conditionsapi.WithEnvironment("Conditions__Met__Contact", metContact);
// Session export (docs/session-export-plan.md). Strava stays off unless the AppHost configuration has
// Export:Strava:ClientId, ClientSecret and RedirectUri (https://<frontend>/export/strava/callback), e.g. in user secrets.
// Auto-export (phase 3) consumes RidingSessionChangedV1 from velotime-statistics and reads closed sessions from Statistics
// with its own service client.
var exportapi = builder.AddProject<Projects.VeloTime_Module_Export_Api>("module-export-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(servicebusconnection)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WithEnvironment("CLIENT_SECRET", exportapisecret)
    .WaitFor(velotimedb);
foreach (var setting in new[] { "ClientId", "ClientSecret", "RedirectUri", "WebhookVerifyToken", "WebhookSubscriptionId" })
{
    if (builder.Configuration[$"Export:Strava:{setting}"] is { Length: > 0 } value)
        exportapi.WithEnvironment($"Export__Strava__{setting}", value);
}

// Challenges (docs/challenges-plan.md) read riders' scores from Statistics, and tell riders about trophies, with their own service client.
var challengesapi = builder.AddProject<Projects.VeloTime_Module_Challenges_Api>("module-challenges-api")
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("OIDC_AUDIENCE", oidcAudience)
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(keycloak)
    .WithEnvironment("CLIENT_SECRET", challengesapisecret)
    .WaitFor(velotimedb);

statisticsapi.WithReference(facilityapi);
challengesapi.WithReference(statisticsapi).WithReference(facilityapi).WithReference(notificationsapi);
exportapi.WithReference(statisticsapi).WithReference(facilityapi).WithReference(notificationsapi);
facilityapi.WithReference(timingapi).WithReference(statisticsapi).WithReference(displaysapi).WithReference(notificationsapi);
// Info screens show their facility's notices and conditions; facility notices check that the facility exists.
displaysapi.WithReference(facilityapi).WithReference(statisticsapi).WithReference(notificationsapi).WithReference(conditionsapi).WithReference(challengesapi);
notificationsapi.WithReference(facilityapi);
// Conditions are fetched for facilities with a map pin and shown only for those with Website in effect.
conditionsapi.WithReference(facilityapi);
timingapi.WithReference(facilityapi).WithReference(statisticsapi);
foreach (var moduleapi in new[] { facilityapi, statisticsapi, timingapi, profilesapi, notificationsapi, displaysapi, conditionsapi, challengesapi })
{
    moduleapi.WithReference(accessapi);
}

var frontend = builder.AddProject<Projects.VeloTime_WebUI_Mud>("frontend")
    .WithExternalHttpEndpoints()
    .WithReference(cache)
    .WithReference(keycloak)
    .WithReference(facilityapi)
    .WithReference(statisticsapi)
    .WithReference(profilesapi)
    .WithReference(notificationsapi)
    .WithReference(displaysapi)
    .WithReference(exportapi)
    .WithReference(challengesapi)
    .WithReference(conditionsapi)
    .WithReference(accessapi)
    .WithReference(timingapi)
    .WithEnvironment("USER_DIRECTORY_CLIENT_SECRET", userdirectorysecret);

// MCP server for AI assistants (docs/mcp-server-plan.md): read-only tools over Statistics, Facilities and Conditions;
// personal access tokens with mcp:read are checked with Access.
builder.AddProject<Projects.VeloTime_Mcp>("mcp")
    .WithExternalHttpEndpoints()
    .WithReference(statisticsapi)
    .WithReference(facilityapi)
    .WithReference(conditionsapi)
    .WithReference(accessapi);

var statsproc = builder.AddProject<Projects.VeloTime_Module_Statistics_Processor>("module-statistics-processor")
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(servicebusconnection)
    .WithReference(facilityapi)
    .WithReference(timingapi)
    .WithReference(notificationsapi)
    // Hourly facility conditions for the session page and rider analysis (docs/atmospheric-conditions-plan.md).
    .WithReference(conditionsapi)
    .WithReference(keycloak)
    .WithEnvironment("CLIENT_SECRET", statisticsprocsecret)
    .WaitFor(velotimedb)
    .WaitFor(facilityapi)
    .WaitFor(timingapi)
    .WithExplicitStart();
var timingproc = builder.AddProject<Projects.VeloTime_Module_Timing_Processor>("module-timing-processor")
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(servicebusconnection)
    .WithReference(keycloak)
    .WithEnvironment("CLIENT_SECRET", timingprocsecret)
    .WaitFor(velotimedb)
    .WithExplicitStart();
// Replay lanes (docs/production-cluster-plan.md Part 3): the same processors consuming only replayed passings.
var timingreplayproc = builder.AddProject<Projects.VeloTime_Module_Timing_Processor>("module-timing-replay-processor")
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(servicebusconnection)
    .WithReference(keycloak)
    .WithEnvironment("CLIENT_SECRET", timingprocsecret)
    .WithEnvironment("Timing__Processor__Mode", "Replay")
    .WaitFor(velotimedb)
    .WithExplicitStart();
var statsreplayproc = builder.AddProject<Projects.VeloTime_Module_Statistics_Processor>("module-statistics-replay-processor")
    .WithReference(cache)
    .WithReference(velotimedb)
    .WithReference(servicebusconnection)
    .WithReference(facilityapi)
    .WithReference(timingapi)
    .WithReference(keycloak)
    .WithEnvironment("CLIENT_SECRET", statisticsprocsecret)
    .WithEnvironment("Statistics__Processor__Mode", "Replay")
    .WaitFor(velotimedb)
    .WaitFor(facilityapi)
    .WaitFor(timingapi)
    .WithExplicitStart();

// The topology job and the agent subscription reconciler need a Manage-rights connection string distinct from the
// runtime MessageBus connection. Without it, local development relies on topology and agent subscriptions that
// already exist.
if (!string.IsNullOrWhiteSpace(builder.Configuration["ConnectionStrings:MessageBusManagement"]))
{
    var servicebusmanagement = builder.AddConnectionString("MessageBusManagement");
    var messagebustopology = builder.AddProject<Projects.VeloTime_MessageBus_Topology>("messagebus-topology")
        .WithReference(servicebusmanagement);
    // The Timing processor's AgentSubscriptionReconciler creates each active agent's control subscription; agents no
    // longer provision their own (docs/agent-onboarding-plan.md, section 4).
    timingproc.WithReference(servicebusmanagement);
    facilityapi.WaitForCompletion(messagebustopology);
    statisticsapi.WaitForCompletion(messagebustopology);
    timingapi.WaitForCompletion(messagebustopology);
    statsproc.WaitForCompletion(messagebustopology);
    timingproc.WaitForCompletion(messagebustopology);
    statsreplayproc.WaitForCompletion(messagebustopology);
    exportapi.WaitForCompletion(messagebustopology);
    conditionsapi.WaitForCompletion(messagebustopology);
    timingreplayproc.WaitForCompletion(messagebustopology);
}

if (seed)
{
    bootstrap = builder.AddProject<Projects.VeloTime_Bootstrap>("bootstrap")
        .WithReference(velotimedb);
    facilityapi.WaitForCompletion(bootstrap);
    statisticsapi.WaitForCompletion(bootstrap);
    timingapi.WaitForCompletion(bootstrap);
    statsproc.WaitForCompletion(bootstrap);
    timingproc.WaitForCompletion(bootstrap);
}

if (migrate)
{
    facilitiesmigrator = builder.AddProject<Projects.VeloTime_Module_Facilities_Migration>("module-facilities-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    statisticsmigrator = builder.AddProject<Projects.VeloTime_Module_Statistics_Migration>("module-statistics-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    timingmigrator = builder.AddProject<Projects.VeloTime_Module_Timing_Migration>("module-timing-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    profilesmigrator = builder.AddProject<Projects.VeloTime_Module_Profiles_Migration>("module-profiles-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    notificationsmigrator = builder.AddProject<Projects.VeloTime_Module_Notifications_Migration>("module-notifications-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    displaysmigrator = builder.AddProject<Projects.VeloTime_Module_Displays_Migration>("module-displays-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    accessmigrator = builder.AddProject<Projects.VeloTime_Module_Access_Migration>("module-access-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    conditionsmigrator = builder.AddProject<Projects.VeloTime_Module_Conditions_Migration>("module-conditions-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    exportmigrator = builder.AddProject<Projects.VeloTime_Module_Export_Migration>("module-export-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);
    challengesmigrator = builder.AddProject<Projects.VeloTime_Module_Challenges_Migration>("module-challenges-migration")
        .WaitFor(velotimedb)
        .WithReference(velotimedb);

    facilityapi.WaitForCompletion(facilitiesmigrator);
    statisticsapi.WaitForCompletion(statisticsmigrator);
    timingapi.WaitForCompletion(timingmigrator);
    profilesapi.WaitForCompletion(profilesmigrator);
    notificationsapi.WaitForCompletion(notificationsmigrator);
    displaysapi.WaitForCompletion(displaysmigrator);
    accessapi.WaitForCompletion(accessmigrator);
    exportapi.WaitForCompletion(exportmigrator);
    conditionsapi.WaitForCompletion(conditionsmigrator);
    challengesapi.WaitForCompletion(challengesmigrator);
    statsproc.WaitForCompletion(statisticsmigrator);
    timingproc.WaitForCompletion(timingmigrator);

    if (bootstrap != null)
    {
        bootstrap.WaitForCompletion(facilitiesmigrator);
        bootstrap.WaitForCompletion(statisticsmigrator);
        bootstrap.WaitForCompletion(timingmigrator);
        bootstrap.WaitForCompletion(displaysmigrator);
        bootstrap.WaitForCompletion(challengesmigrator);
    }
}

builder.Build().Run();
