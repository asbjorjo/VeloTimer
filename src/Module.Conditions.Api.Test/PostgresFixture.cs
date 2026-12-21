using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Conditions.Storage;
using VeloTime.TestSupport;

namespace VeloTime.Module.Conditions.Api.Test;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (IntegrationEnvironment.IsMissing(PostgresFixture.ConfigurationKey))
            Skip = $"Requires {PostgresFixture.ConfigurationKey} (an admin connection with Database=postgres).";
    }
}

/// <summary>A throwaway database with the Conditions migrations applied.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string ConfigurationKey = "CONDITIONS_API_TEST_ADMIN_CONNECTION";
    private readonly string databaseName = "conditions_api_test_" + Guid.NewGuid().ToString("N");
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
        try
        {
            await using var context = CreateContext();
            await context.Database.MigrateAsync();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public ConditionsDbContext CreateContext() => new(new DbContextOptionsBuilder<ConditionsDbContext>()
        .UseNpgsql(ConnectionString, options => options.MigrationsHistoryTable("__ef_migrations_history", "ef"))
        .UseSnakeCaseNamingConvention()
        .Options);

    public async Task ResetAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("TRUNCATE conditions.source, conditions.reading CASCADE;", connection);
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
