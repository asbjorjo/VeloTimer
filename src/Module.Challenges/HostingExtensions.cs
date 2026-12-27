using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges;

public static class HostingExtensions
{
    /// <summary>
    /// Challenges: storage, what admins and riders do, and the worker. The host supplies <see cref="IChallengeFacilitySource"/>,
    /// <see cref="IChallengeScoreSource"/> and <see cref="ITrophyNoticeSender"/>.
    /// </summary>
    public static IHostApplicationBuilder AddModuleChallenges(this IHostApplicationBuilder builder)
    {
        builder.AddModuleStorage<ChallengesDbContext>(connectionName: "velotimedb");
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped<ChallengeService>();
        builder.Services.AddScoped<ChallengeRefresher>();
        builder.Services.AddScoped<RiderChallengeService>();
        builder.Services.AddScoped<ScreenChallengeService>();
        builder.Services.AddScoped<RiderTeamService>();
        builder.Services.AddScoped<TeamAdministrationService>();
        builder.Services.AddScoped<TrophyNotices>();
        // Build-time OpenAPI generation starts the host without a database.
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
            builder.Services.AddHostedService<ChallengeWorker>();
        return builder;
    }
}
