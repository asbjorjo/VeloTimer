using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Export.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Module.Export.Api.Test;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (IntegrationEnvironment.IsMissing(PostgresFixture.ConfigurationKey))
            Skip = $"Requires {PostgresFixture.ConfigurationKey} (Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=...).";
    }
}

/// <summary>A throwaway database per test class, migrated with the Export migrations.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string ConfigurationKey = "EXPORT_API_TEST_ADMIN_CONNECTION";
    private readonly string databaseName = "export_api_test_" + Guid.NewGuid().ToString("N");
    private string? adminConnectionString;
    private bool created;

    public string ConnectionString { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var configured = IntegrationEnvironment.Get(ConfigurationKey);
        if (string.IsNullOrWhiteSpace(configured)) return;
        var admin = new NpgsqlConnectionStringBuilder(configured) { Pooling = false };
        if (!string.Equals(admin.Database, "postgres", StringComparison.Ordinal))
            throw new InvalidOperationException($"{ConfigurationKey} must explicitly target Database=postgres.");
        adminConnectionString = admin.ConnectionString;
        await using (var connection = new NpgsqlConnection(adminConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\" TEMPLATE template0", connection);
            await command.ExecuteNonQueryAsync();
        }
        created = true;
        ConnectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName }.ConnectionString;
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public ExportDbContext CreateContext() => new(new DbContextOptionsBuilder<ExportDbContext>()
        .UseNpgsql(ConnectionString, options => options.MigrationsHistoryTable("__ef_migrations_history", "ef"))
        .UseSnakeCaseNamingConvention()
        .Options);

    public async Task ResetAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "TRUNCATE export.connection, export.job, export.rate_limit, export.session_watch, export.lap_point_choice;";
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (!created) return;
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE \"{databaseName}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
        created = false;
    }
}
