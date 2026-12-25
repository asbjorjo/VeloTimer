using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Components;

/// <summary>
/// What an operator needs to run an agent with docker compose, built in the browser next to a new enrollment code: the
/// shared compose file and collector config from <c>agent/deploy/</c> (embedded) and a filled-in <c>.env</c>. The
/// database password is generated here and never sent to VeloTime.
/// </summary>
public static class AgentDeployment
{
    private const string ResourcePrefix = "VeloTime.WebUI.Mud.Client.AgentDeploy.";
    public const string ComposeFileName = "docker-compose.yml";
    public const string CollectorFileName = "otel-collector.yaml";

    /// <summary>
    /// A random database password: letters and digits only, so it needs no quoting in .env, compose interpolation or a
    /// connection string. 32 characters of 62 is about 190 bits.
    /// </summary>
    public static string GenerateDatabasePassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32);

    /// <summary>The compose variable for an agent type reported as <c>X2</c>, <c>P3</c> or <c>Atmos</c>: lower case, or empty when unknown.</summary>
    public static string ComposeAgentType(string? agentType) =>
        string.IsNullOrWhiteSpace(agentType) ? "" : agentType.Trim().ToLowerInvariant();

    public static string FolderName(EnrollmentCodeDTO code) => $"velotime-agent-{code.AgentId}";
    public static string ZipFileName(EnrollmentCodeDTO code) => $"{FolderName(code)}.zip";
    public static string EnvFileName(EnrollmentCodeDTO code) => $"{code.AgentId}.env";

    /// <summary>
    /// The .env for <c>agent/deploy/docker-compose.yml</c>: its required variables filled in and its optional ones
    /// commented out at their defaults. The agent repositories' <c>deploy/.env.example</c> follows the same layout.
    /// </summary>
    public static string EnvFile(EnrollmentCodeDTO code, string? agentType, string databasePassword)
    {
        var type = ComposeAgentType(agentType);
        var expires = code.ExpiresAtUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return string.Join('\n',
            $"# VeloTime agent {code.AgentId}, from Admin > Timing installations > Agent access.",
            "# Settings for docker-compose.yml: keep this file as .env next to it. .env holds secrets: keep it out",
            "# of source control. Before docker compose up -d, run docker login velotimeagents.azurecr.io with the",
            "# installation's registry login (Agent access > Agent images); automatic updates pull with it too.",
            "",
            "# ---------------------------------------------------------------------------------------------",
            "# Required",
            "# ---------------------------------------------------------------------------------------------",
            "",
            "# The agent type, which picks the image velotimeagents.azurecr.io/agents/velotime-agent-<type>",
            "# and names the Compose project velotime-<type>: x2, p3 or atmos.",
            $"AGENT_TYPE={type}",
            "",
            "# The installation's agent ID and the one-time enrollment code. The code carries the VeloTime API",
            $"# address, works once and until {expires} UTC, and is needed only for the first start:",
            "# later starts reuse the identity stored in the agent database. A new code makes the agent enroll",
            "# again (and revokes the previous credential). Decoders or the timing server, replay limits and log",
            "# levels are set on the installation's Configuration tab in Admin.",
            $"AGENT_ID={code.AgentId}",
            $"ENROLLMENT_CODE={code.Code}",
            "",
            "# Password for the agent database. Used both to create the database and by the agent. Generated",
            "# in the browser and not stored by VeloTime: the database is created with it on the first start,",
            "# so keep this file with the database volume.",
            $"POSTGRES_PASSWORD={databasePassword}",
            "",
            "# ---------------------------------------------------------------------------------------------",
            "# Optional (defaults shown)",
            "# ---------------------------------------------------------------------------------------------",
            "",
            "# Agent image tag: latest for the latest stable release, alpha for the latest alpha release, or a",
            "# published version to pin one. latest and alpha are moving tags that automatic updates follow. An",
            "# agent type without a stable release yet has no latest image: use alpha until it has one.",
            "#AGENT_VERSION=latest",
            "",
            "# Automatic agent updates (Watchtower checks the image tag every WATCHTOWER_INTERVAL seconds).",
            "#AGENT_AUTOUPDATE=true",
            "#WATCHTOWER_INTERVAL=300",
            "# Docker config.json holding the registry login Watchtower pulls with. It must exist.",
            "#WATCHTOWER_DOCKER_CONFIG=~/.docker/config.json",
            "",
            "# Telemetry export, off by default. To turn it on, enable the telemetry profile and set the OTLP/gRPC",
            "# endpoint the collector forwards logs, metrics and traces to, e.g. https://otel.example.org:4317.",
            "#COMPOSE_PROFILES=telemetry",
            "#OTLP_EXPORT_ENDPOINT=",
            "#OTLP_EXPORT_INSECURE=false",
            "#DEPLOYMENT_ENVIRONMENT=production",
            "",
            "# Compose project name, which also names the database volume (default velotime-<AGENT_TYPE>), and the",
            "# image without tag (default velotimeagents.azurecr.io/agents/velotime-agent-<AGENT_TYPE>).",
            "#COMPOSE_PROJECT_NAME=",
            "#AGENT_IMAGE=",
            "",
            "# Agent database name and user.",
            "#POSTGRES_DB=velotime_agent",
            "#POSTGRES_USER=velotime",
            "");
    }

    /// <summary>A zip holding one folder with docker-compose.yml, otel-collector.yaml and .env.</summary>
    public static byte[] Bundle(EnrollmentCodeDTO code, string? agentType, string databasePassword)
    {
        var folder = FolderName(code);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, $"{folder}/{ComposeFileName}", Resource(ComposeFileName));
            Add(zip, $"{folder}/{CollectorFileName}", Resource(CollectorFileName));
            Add(zip, $"{folder}/.env", EnvFile(code, agentType, databasePassword));
        }
        return buffer.ToArray();
    }

    /// <summary>An embedded file from agent/deploy/.</summary>
    public static string Resource(string fileName)
    {
        using var stream = typeof(AgentDeployment).Assembly.GetManifestResourceStream(ResourcePrefix + fileName)
            ?? throw new InvalidOperationException($"Embedded agent deployment file {fileName} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void Add(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }
}
