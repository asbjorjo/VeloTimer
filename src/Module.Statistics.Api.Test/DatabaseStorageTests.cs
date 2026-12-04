using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Admin database size report (statistics data model review).</summary>
public sealed class DatabaseStorageTests
{
    private const string Path = "/api/statistics/admin/storage";

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    [InlineData("timing-admin", HttpStatusCode.Forbidden)]
    public async Task RequiresStatisticsAdministration(string? role, HttpStatusCode expected)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = host.App.CreateClient();
        if (role is null) client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        else client.DefaultRequestHeaders.Add("X-Test-Role", role);
        Assert.Equal(expected, (await client.GetAsync(Path)).StatusCode);
    }

    [Fact]
    public async Task SqliteHostsAnswerNotFound()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = Admin(host);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_ListsTablesAndIndexesLargestFirst()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        using var client = Admin(host);
        using var response = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var storage = (await response.Content.ReadFromJsonAsync<DatabaseStorageDTO>())!;

        Assert.True(storage.DatabaseBytes > 0);
        Assert.DoesNotContain(storage.Tables, table => table.Schema is "pg_catalog" or "information_schema");
        var entries = Assert.Single(storage.Tables, table => table is { Schema: "statistics", Table: "statistics_entry" });
        Assert.Contains(entries.Indexes, index => index.Name == "ix_statistics_entry_time_end_id");
        Assert.Equal(entries.Indexes.OrderByDescending(index => index.Bytes).Select(index => index.Bytes),
            entries.Indexes.Select(index => index.Bytes));
        Assert.True(entries.TotalBytes >= entries.HeapBytes + entries.IndexBytes);
        Assert.Equal(storage.Tables.OrderByDescending(table => table.TotalBytes).Select(table => table.TotalBytes),
            storage.Tables.Select(table => table.TotalBytes));
    }

    private static HttpClient Admin(PublicStatisticsTestHost host)
    {
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        return client;
    }
}
