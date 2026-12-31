using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.WebUI.Mud.Client;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddMudServices();
builder.Services.AddMudLocalization();
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
builder.Services.AddScoped<UnsavedChangesTracker>();
builder.Services.AddScoped<IDisplayPreferenceService, DisplayPreferenceHttpService>();
builder.Services.AddScoped<IHomeFacilityService, HomeFacilityHttpService>();
builder.Services.AddScoped<IAdminFacilityService, AdminFacilityHttpService>();
builder.Services.AddScoped<AdminFacilityChoice>();
builder.Services.AddScoped<DisplayPreferenceState>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Theme.ThemeState>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Privacy.CookieConsentState>();

builder.Services.AddAuthorizationCore(AdministrationPolicies.Configure);
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthenticationStateDeserialization();

builder.Services.AddScoped(_ =>
{
	var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);
	return new HttpClient(new BffAntiforgeryHandler(baseAddress)
	{
		InnerHandler = new HttpClientHandler()
	}) { BaseAddress = baseAddress };
});
builder.Services.AddScoped<IFacilityService, FacilityHttpService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Maps.IMapBasemapService, VeloTime.WebUI.Mud.Client.Maps.MapBasemapHttpService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Maps.IFacilityMapService, VeloTime.WebUI.Mud.Client.Maps.FacilityMapHttpService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService, VeloTime.WebUI.Mud.Client.Conditions.FacilityConditionsHttpService>();
builder.Services.AddScoped<ITimingService, TimingHttpService>();
builder.Services.AddScoped<IStatisticsService, StatisticsHttpService>();
builder.Services.AddScoped<IRiderSessionService, RiderSessionHttpService>();
builder.Services.AddScoped<IDeviceRecordingService, DeviceRecordingHttpService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService, VeloTime.WebUI.Mud.Client.Conditions.RiderConditionsHttpService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService, VeloTime.WebUI.Mud.Client.Conditions.RacePaceHttpService>();
builder.Services.AddScoped<IExportService, ExportHttpService>();
builder.Services.AddScoped<IRiderOverviewService, RiderOverviewHttpService>();
builder.Services.AddScoped<IRankingProfileService, RankingProfileHttpService>();
builder.Services.AddScoped<IRiderLiveService, RiderLiveHttpService>();
builder.Services.AddScoped<IStatisticsAdministrationService, StatisticsAdministrationHttpService>();
builder.Services.AddScoped<ITransponderManagementService, TransponderManagementHttpService>();
builder.Services.AddScoped<ITransponderOwnerService, TransponderOwnerHttpService>();
builder.Services.AddScoped<ITransponderStatusService, TransponderStatusHttpService>();
builder.Services.AddScoped<IInfrastructureAdministrationService, InfrastructureAdministrationHttpService>();
builder.Services.AddScoped<ILoopHealthAdministrationService, LoopHealthAdministrationHttpService>();
builder.Services.AddScoped<IDeadLetterService, DeadLetterHttpService>();
builder.Services.AddScoped<ITranspondersSeenService, TranspondersSeenHttpService>();
builder.Services.AddScoped<IDernyTransponderService, DernyTransponderHttpService>();
builder.Services.AddScoped<ILeaderboardExclusionService, LeaderboardExclusionHttpService>();
builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsAdminService, VeloTime.WebUI.Mud.Client.Conditions.FacilityConditionsAdminHttpService>();
builder.Services.AddScoped<IFacilityActivityService, FacilityActivityHttpService>();
builder.Services.AddScoped<IFacilityOverviewService, FacilityOverviewHttpService>();
builder.Services.AddScoped<IAdminLookupService, AdminLookupHttpService>();
builder.Services.AddScoped<IProfileService, ProfileHttpService>();
builder.Services.AddScoped<IAuthDebugService, AuthDebugHttpService>();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<INotificationsService, NotificationsHttpService>();
builder.Services.AddScoped<IBugReportService, NotificationsHttpService>();
builder.Services.AddScoped<NotificationsState>();
builder.Services.AddScoped<IDisplaysAdministrationService, DisplaysAdministrationHttpService>();
builder.Services.AddScoped<IChallengesAdministrationService, ChallengesAdministrationHttpService>();
builder.Services.AddScoped<IChallengesService, ChallengesHttpService>();
builder.Services.AddScoped<IAccessAdministrationService, AccessAdministrationHttpService>();
builder.Services.AddScoped<IRidingTeamsService, RidingTeamsHttpService>();
builder.Services.AddScoped<ITeamEffortsService, TeamEffortsHttpService>();

await builder.Build().RunAsync();
