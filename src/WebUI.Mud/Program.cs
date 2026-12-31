using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using MudBlazor.Extensions;
using MudBlazor.Services;
using StackExchange.Redis;
using VeloTime.Module.Common;
using VeloTime.WebUI.Keycloak;
using VeloTime.WebUI.Mud;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Components;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Services;
using VeloTime.WebUI.Mud.Localization;
using Yarp.ReverseProxy.Transforms;
using VeloTime.Module.Profiles.Client;
using VeloTime.WebUI.Mud.Notifications;
using VeloTime.WebUI.Mud.Privacy;
using VeloTime.WebUI.Mud.Challenges;
using VeloTime.WebUI.Mud.Displays;
using VeloTime.WebUI.Mud.Access;
using VeloTime.WebUI.Mud.Caching;

const string VELOTIME_OIDC_SCHEME = "VeloTimeOIDC";

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
// The Strava webhook path holds its key, and hosting diagnostics put the raw path in request-start logs and in the
// request log scope (RequestPath) of every log written during a request: off whatever the config says. Logs still
// correlate with traces through TraceId/SpanId.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
CultureResolver.Configure(builder);

builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = VELOTIME_OIDC_SCHEME;
    })
    .AddKeycloakOpenIdConnect(
        serviceName: "keycloak",
        realm: "velotime",
        authenticationScheme: VELOTIME_OIDC_SCHEME,
        options =>
        {
            options.ClientId = "velotime.webui";
            options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.TokenValidationParameters.NameClaimType = "preferred_username";

            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("velotime");

            options.SaveTokens = true;
            options.CorrelationCookie.IsEssential = true;
            options.NonceCookie.IsEssential = true;
            if (builder.Environment.IsDevelopment())
            {
                options.RequireHttpsMetadata = false;
            }
            else
            {
                options.Authority = builder.Configuration.GetConnectionString("keycloak");
            }
        })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.AccessDeniedPath = "/access-denied";
        options.Cookie.IsEssential = true;
        // Sliding: a visit past half the lifetime renews it. OidcEvents marks the sign-in persistent.
        options.ExpireTimeSpan = VeloTime.WebUI.Mud.Client.Privacy.CookieRegister.SignInLifetime;
        options.SlidingExpiration = true;
    });

builder.Services.AddScoped<AuthenticationStateProvider, ServerAuthenticationStateProvider>();
builder.Services.AddCascadingAuthenticationState();

builder.Services.ConfigureCookieOidc(CookieAuthenticationDefaults.AuthenticationScheme, VELOTIME_OIDC_SCHEME);

builder.Services.AddAdministrationAuthorization();
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.IsEssential = true;
});
builder.AddVeloTimeCookiePolicy();

//builder.Services.AddMemoryCache();
builder.AddModuleCache();
// Busy public reads (info screens, anonymous statistics and facilities) share responses through Valkey.
builder.Services.AddPublicOutputCache();

builder.Services.AddDataProtection()
    .SetApplicationName("VeloTime.WebUI");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConnectionMultiplexer>((options, redis) =>
        options.XmlRepository = new RedisXmlRepository(() => redis.GetDatabase(), "velotime:webui:dataprotection-keys"));

builder.Services.AddSingleton<ITicketStore, DistributedTicketStore>();

// Add MudBlazor services
builder.Services.AddMudServices();
builder.Services.AddMudLocalization();
builder.Services.AddTransient<MudBlazor.MudLocalizer, VeloTime.WebUI.Mud.Client.Services.LocalizedMudLocalizer>();
builder.Services.AddScoped<UnsavedChangesTracker>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization(options => options.SerializeAllClaims = true);

builder.Services.AddHttpContextAccessor();

//builder.Services.AddScoped<AccessTokenHandler>();

//builder.Services.AddHttpForwarder();

builder.Services
    .AddOpenIdConnectAccessTokenManagement()
    .AddBlazorServerAccessTokenManagement<ServerSideTokenStore>();

WebUiCacheUserAccessor.Register(builder.Services);

builder.Services.AddTransient<CookieEvents>();
builder.Services.AddTransient<OidcEvents>();
builder.Services.AddTransient<NewRiderProfile>();

builder.Services
    .AddHttpClient<IKeycloakClient, KeycloakClient>((provider, client) =>
    {
        client.BaseAddress = new System.Uri("https+http://keycloak/realms/");
    })
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler();

// User directory reads (owner names, grant by email) use the frontend's own service account, so administrators need
// no Keycloak roles: the BFF checks AccessPolicies before every lookup (api/access-contract.md "User directory").
builder.AddUserDirectoryIdentity();
builder.Services
    .AddHttpClient<VeloTime.WebUI.KeycloakAdmin.IKeycloakAdminClient, VeloTime.WebUI.KeycloakAdmin.KeycloakAdminClient>(client =>
        client.BaseAddress = new Uri("https+http://keycloak/"))
    .AddDefaultAccessTokenResiliency()
    .AddClientCredentialsTokenHandler(UserDirectoryIdentity.ClientName);

builder.Services
    .AddFacilitiesClient()
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler();
builder.Services.AddFacilityVisibility();
builder.Services
    .AddStatisticsClient()
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler()
    // Last, so it sees whether the request got a token.
    .AddHttpMessageHandler(() => new VeloTime.Module.Statistics.Client.SignedOutCallerHandler());
builder.Services
    .AddTimingClient()
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler();
builder.Services
    .AddProfilesClient()
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler();

// Public conditions reads are anonymous and the same with or without a token; the facility admin routes need the user's.
builder.Services
    .AddConditionsClient()
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler();

builder.Services
    .AddExportClient()
    .AddDefaultAccessTokenResiliency()
    .AddSignedInUserAccessTokenHandler();
// Strava's webhook is anonymous: forwarded to the Export API without a token (it can only remove data there).
// The URL carries the webhook key: no request logging for this client (traces redact it, see SecretPaths).
builder.Services.AddHttpClient(VeloTime.WebUI.Mud.Endpoints.ExportEndpoints.WebhookClient,
        client => client.BaseAddress = new Uri("https+http://module-export-api"))
    .RemoveAllLoggers();

builder.Services.AddScoped<IProfileService, ProfileService>();
builder.Services.AddScoped<IExportCourseSource, FacilitiesExportCourseSource>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddScoped<IExportService>(provider => provider.GetRequiredService<ExportService>());
builder.Services.AddScoped<WebUiCache>();
builder.Services.AddScoped<IDisplayPreferenceService, DisplayPreferenceService>();
builder.Services.AddScoped<IHomeFacilityService, HomeFacilityService>();
builder.Services.AddScoped<IAdminFacilityService, AdminFacilityService>();
builder.Services.AddScoped<AdminFacilityChoice>();
builder.Services.AddScoped<ILanguagePreferenceService, LanguagePreferenceService>();
builder.Services.AddScoped<DisplayPreferenceState>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Theme.ThemeState>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Privacy.CookieConsentState>();
builder.Services.AddScoped<IAuthDebugService, AuthDebugService>();
builder.Services.AddScoped<IFacilityService, FacilityService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Maps.IFacilityMapService>(services => (FacilityService)services.GetRequiredService<IFacilityService>());
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService, FacilityConditionsService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsAdminService, FacilityConditionsAdminService>();
builder.Services.AddSingleton<VeloTime.WebUI.Mud.Client.Maps.IMapBasemapService, VeloTime.WebUI.Mud.Client.Maps.ConfiguredMapBasemapService>();
builder.Services.AddScoped<IStatisticsService, StatisticsService>();
builder.Services.AddScoped<IRiderSessionService, RiderSessionService>();
builder.Services.AddScoped<IDeviceRecordingService, DeviceRecordingService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService, RiderConditionsService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService, RacePaceService>();
builder.Services.AddScoped<ITeamEffortsService, TeamEffortsService>();
builder.Services.AddScoped<IRiderOverviewService, RiderOverviewService>();
builder.Services.AddScoped<IRankingProfileService, RankingProfileService>();
// The live stream stays open for hours: no resilience handler (its total timeout would end it) and no client timeout.
// RemoveAllResilienceHandlers is experimental, but the only way to drop the default handler from one client.
#pragma warning disable EXTEXP0001
builder.Services
    .AddHttpClient(RiderLiveService.HttpClientName, client =>
    {
        client.BaseAddress = new("https+http://module-statistics-api");
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .RemoveAllResilienceHandlers()
    .AddSignedInUserAccessTokenHandler();
// The public facility stream, one per facility for all browsers: read as a service, so no token handler. The BFF route
// decides who may watch (FacilityLiveEndpoints).
builder.Services
    .AddHttpClient(FacilityLiveRelay.HttpClientName, client =>
    {
        client.BaseAddress = new("https+http://module-statistics-api");
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddOptions<FacilityLiveRelayOptions>().BindConfiguration(FacilityLiveRelayOptions.Section)
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton(services => new FacilityLiveRelay(services.GetRequiredService<IHttpClientFactory>(),
    services.GetService<TimeProvider>() ?? TimeProvider.System,
    services.GetRequiredService<IOptions<FacilityLiveRelayOptions>>(), services.GetRequiredService<ILogger<FacilityLiveRelay>>()));
builder.Services.AddScoped<IRiderLiveService, RiderLiveService>();
#pragma warning disable EXTEXP0001 // See AgentRegistryTimingClient and DeadLetterTimingClient: no standard handler retries or timeouts.
builder.Services
    .AddHttpClient(AgentRegistryTimingClient.HttpClientName, client =>
    {
        client.BaseAddress = new("https+http://module-timing-api");
        client.Timeout = AgentRegistryTimingClient.Timeout;
    })
    .RemoveAllResilienceHandlers()
    .AddSignedInUserAccessTokenHandler();
builder.Services
    .AddHttpClient(DeadLetterTimingClient.HttpClientName, client =>
    {
        client.BaseAddress = new("https+http://module-timing-api");
        client.Timeout = DeadLetterTimingClient.Timeout;
    })
    .RemoveAllResilienceHandlers()
    .AddSignedInUserAccessTokenHandler();
#pragma warning restore EXTEXP0001
builder.Services.AddScoped(services => new DeadLetterTimingClient(new VeloTime.Module.Timing.Client.TimingClient(
    services.GetRequiredService<IHttpClientFactory>().CreateClient(DeadLetterTimingClient.HttpClientName))));
builder.Services.AddScoped(services => new AgentRegistryTimingClient(new VeloTime.Module.Timing.Client.TimingClient(
    services.GetRequiredService<IHttpClientFactory>().CreateClient(AgentRegistryTimingClient.HttpClientName))));
builder.Services.AddScoped<IStatisticsAdministrationService, StatisticsAdministrationService>();
builder.Services.AddScoped<ITransponderManagementService, TransponderManagementService>();
builder.Services.AddScoped<ITransponderOwnerService, TransponderOwnerService>();
builder.Services.AddScoped<ITransponderStatusService, TransponderStatusService>();
builder.Services.AddScoped<IInfrastructureAdministrationService, InfrastructureAdministrationService>();
builder.Services.AddScoped<ILoopHealthAdministrationService, LoopHealthAdministrationService>();
builder.Services.AddScoped<IDeadLetterService, DeadLetterService>();
builder.Services.AddScoped<ITranspondersSeenService, TranspondersSeenService>();
builder.Services.AddScoped<IDernyTransponderService, DernyTransponderService>();
builder.Services.AddScoped<ILeaderboardExclusionService, LeaderboardExclusionService>();
builder.Services.AddScoped<IFacilityActivityService, FacilityActivityService>();
builder.Services.AddScoped<IFacilityOverviewService, FacilityOverviewService>();
builder.Services.AddScoped<IAdminLookupService, AdminLookupService>();
builder.Services.AddScoped<ITimingService, TimingService>();
builder.AddWebUiNotifications();
builder.AddWebUiDisplays();
builder.AddWebUiChallenges();
builder.AddWebUiAccess();

var app = builder.Build();

app.UseForwardedHeadersOnce();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.Use((context, next) =>
    {
        context.Request.Scheme = "https";
        return next(context);
    });
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// Before anything that writes cookies: drops non-essential cookies until the visitor consents.
app.UseCookiePolicy();
app.UseAuthentication();
app.UseRequestLocalization();
app.UseAuthorization();
app.UseAntiforgery();
// Before the output cache, which would hand a refused viewer the stored screen.
app.UseDisplayAccess();
// After authentication: signed-in visitors skip the anonymous-only policies (PublicOutputCachePolicy).
app.UseOutputCache();

// Kubernetes readiness and liveness probes (docs/production-cluster-plan.md Part 2).
app.MapDefaultEndpoints();
// Static files never need the user's grants (AccessClaimsTransformation).
app.MapStaticAssets().WithMetadata(VeloTime.WebUI.Mud.Access.SkipAccessClaimsMetadata.Instance);

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(VeloTime.WebUI.Mud.Client._Imports).Assembly);

app.MapGroup("/authentication").MapLoginAndLogout();
app.MapBffEndpoints();
app.MapExportRedirectEndpoints();
app.MapNotificationBffEndpoints();
app.MapBugReportBffEndpoints();
app.MapDisplayScreenEndpoints();
app.MapFacilityLiveEndpoints();
app.MapDisplayAdministrationBffEndpoints();
app.MapChallengeAdministrationBffEndpoints();
app.MapChallengeBffEndpoints();
app.MapAccessBffEndpoints();
app.MapRidingTeamBffEndpoints();
app.MapLanguageSelectionEndpoints();
app.MapCookieConsentEndpoints();
app.MapLegacyRiderRouteEndpoints();

app.Run();
