using System.IO.Compression;
using System.Text.RegularExpressions;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;

namespace VeloTime.Platform.Test;

/// <summary>The docker compose download next to a new enrollment code (agent/deploy).</summary>
public sealed partial class AgentDeploymentTests
{
    private static readonly EnrollmentCodeDTO Code = new()
    {
        AgentId = "x2-new-venue",
        Code = "VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2",
        ExpiresAtUtc = new DateTime(2026, 12, 18, 11, 30, 0, DateTimeKind.Utc)
    };

    [Fact]
    public void EnvFile_SetsTheRequiredComposeVariables()
    {
        // A generated value, not a literal: secret scanners flag "PASSWORD=<literal>" in source.
        var databasePassword = AgentDeployment.GenerateDatabasePassword();
        var file = AgentDeployment.EnvFile(Code, "X2", databasePassword);

        Assert.Equal(
            ["AGENT_TYPE=x2", "AGENT_ID=x2-new-venue", "ENROLLMENT_CODE=VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2",
             $"POSTGRES_PASSWORD={databasePassword}"],
            Settings(file).Select(setting => $"{setting.Key}={setting.Value}"));
        Assert.Contains("until 2026-12-18 11:30 UTC", file);
        Assert.EndsWith("\n", file);
        Assert.Equal("x2-new-venue.env", AgentDeployment.EnvFileName(Code));
    }

    [Fact]
    public void AtmosphericSensors_FillInTheAtmosAgentType()
    {
        var file = AgentDeployment.EnvFile(Code, TimingSystems.AgentType(TimingSystems.AtmosphericSensor), AgentDeployment.GenerateDatabasePassword());

        Assert.Contains("\nAGENT_TYPE=atmos\n", file);
    }

    [Fact]
    public void TimingSystems_MatchTheOnesTimingAccepts()
    {
        Assert.Equal(Enum.GetNames<Module.Timing.Model.TimingSystem>(), TimingSystems.All);
        Assert.Equal(["X2", "P3", "Atmos"], TimingSystems.AgentTypes);
        Assert.Null(TimingSystems.AgentType(TimingSystems.Unknown));
    }

    [Fact]
    public void EnvFile_LeavesTheAgentTypeEmptyWhenTheInstallationHasNone()
    {
        var file = AgentDeployment.EnvFile(Code, null, AgentDeployment.GenerateDatabasePassword());

        Assert.Contains("\nAGENT_TYPE=\n", file);
    }

    [Fact]
    public void EnvFile_FillsEveryVariableTheComposeFileRequires()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "agent", "deploy", "docker-compose.yml"));
        var required = RequiredVariable().Matches(compose).Select(match => match.Groups[1].Value).ToHashSet();
        var settings = Settings(AgentDeployment.EnvFile(Code, "P3", AgentDeployment.GenerateDatabasePassword()));

        Assert.Equal(["AGENT_ID", "AGENT_TYPE"], required.Order());
        // POSTGRES_PASSWORD has no ":?" (secret scanners flag it); the postgres service refuses to start without it.
        Assert.All(required.Append("POSTGRES_PASSWORD"), name => Assert.False(string.IsNullOrEmpty(settings.GetValueOrDefault(name)), name));
        // Optional settings are commented out at their defaults, and every one of them is a variable the compose file reads.
        foreach (var line in AgentDeployment.EnvFile(Code, "P3", "x").Split('\n').Where(line => line.StartsWith("#") && line.Contains('=')))
        {
            var name = line.TrimStart('#').Split('=')[0];
            if (Regex.IsMatch(name, "^[A-Z_]+$"))
                Assert.True(compose.Contains("${" + name) || name == "COMPOSE_PROFILES", $"{name} is not read by docker-compose.yml");
        }
    }

    [Fact]
    public void Bundle_HoldsTheSharedComposeFilesAndTheEnvInOneFolder()
    {
        var databasePassword = AgentDeployment.GenerateDatabasePassword();
        using var zip = new ZipArchive(new MemoryStream(AgentDeployment.Bundle(Code, "X2", databasePassword)));

        Assert.Equal(
            ["velotime-agent-x2-new-venue/.env", "velotime-agent-x2-new-venue/docker-compose.yml", "velotime-agent-x2-new-venue/otel-collector.yaml"],
            zip.Entries.Select(entry => entry.FullName).Order());
        Assert.Equal(AgentDeployment.EnvFile(Code, "X2", databasePassword), Read(zip, ".env"));
        Assert.Equal(File.ReadAllText(Path.Combine(RepositoryRoot(), "agent", "deploy", "docker-compose.yml")), Read(zip, "docker-compose.yml"));
        Assert.Equal(File.ReadAllText(Path.Combine(RepositoryRoot(), "agent", "deploy", "otel-collector.yaml")), Read(zip, "otel-collector.yaml"));
        Assert.Equal("velotime-agent-x2-new-venue.zip", AgentDeployment.ZipFileName(Code));
    }

    [Fact]
    public void GeneratedDatabasePassword_IsLongAlphanumericAndNew()
    {
        var first = AgentDeployment.GenerateDatabasePassword();
        var second = AgentDeployment.GenerateDatabasePassword();

        Assert.Equal(32, first.Length);
        Assert.All(first, c => Assert.True(char.IsAsciiLetterOrDigit(c), $"'{c}' needs quoting in .env"));
        Assert.NotEqual(first, second);
    }

    private static Dictionary<string, string> Settings(string envFile) => envFile.Split('\n')
        .Where(line => line.Length > 0 && !line.StartsWith('#'))
        .Select(line => line.Split('=', 2))
        .ToDictionary(parts => parts[0], parts => parts[1]);

    private static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry($"velotime-agent-x2-new-venue/{name}")!.Open());
        return reader.ReadToEnd();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("VeloTimer.sln not found above the test output.");
    }

    [GeneratedRegex(@"\$\{([A-Z_]+):\?")]
    private static partial Regex RequiredVariable();
}
