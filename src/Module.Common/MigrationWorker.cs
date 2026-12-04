using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Diagnostics;

namespace VeloTime.Module.Common;

public class MigrationWorker<T>(
    IServiceProvider serviceProvider,
    IHostApplicationLifetime hostApplicationLifetime) : BackgroundService where T : DbContext
{
    public const string ActivitySourceName = "Migration";
    private static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var activity = ActivitySource.StartActivity("Applying Migrations", ActivityKind.Client);

        try
        {
            using var scope = serviceProvider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<T>();

            await ApplyMigrationsAsync(dbContext, stoppingToken);
            stoppingToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            // StopHost can shut down normally after a background-service failure.
            Environment.ExitCode = 1;
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            activity?.AddException(ex);
            throw;
        }

        hostApplicationLifetime.StopApplication();
    }

    /// <summary>
    /// Migrations build indexes on large tables; the default 30 second command timeout cancels such
    /// a build halfway and the retrying execution strategy then re-runs a partly applied migration.
    /// </summary>
    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromHours(2);

    private static async Task ApplyMigrationsAsync(T dbContext, CancellationToken cancellationToken)
    {
        dbContext.Database.SetCommandTimeout(CommandTimeout);
        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        });
    }

    protected static async Task SeedDataAsync(T dbContext, CancellationToken cancellationToken)
    {
        // Implement data seeding logic here if needed
        await Task.CompletedTask;
    }
}
