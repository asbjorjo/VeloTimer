using Azure.Core;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.Configuration;

namespace VeloTime.Module.Common.Azure;

/// <summary>
/// How a host reaches Service Bus: with <see cref="AzureFederatedIdentity"/> when <c>AzureIdentity</c> and
/// <c>MessageBus:FullyQualifiedNamespace</c> are set, otherwise with the <c>ConnectionStrings:MessageBus</c> SAS
/// connection string.
/// </summary>
public sealed class MessageBusConnection
{
    public const string NamespaceKey = "MessageBus:FullyQualifiedNamespace";

    private MessageBusConnection(string connectionName, string? connectionString, string? fullyQualifiedNamespace, TokenCredential? credential)
    {
        ConnectionName = connectionName;
        ConnectionString = connectionString;
        FullyQualifiedNamespace = fullyQualifiedNamespace;
        Credential = credential;
    }

    /// <summary>The <c>ConnectionStrings</c> entry used when no identity is configured.</summary>
    public string ConnectionName { get; }
    public string? ConnectionString { get; }
    public string? FullyQualifiedNamespace { get; }
    public TokenCredential? Credential { get; }
    public bool UsesIdentity => Credential is not null;
    public bool IsConfigured => UsesIdentity || !string.IsNullOrWhiteSpace(ConnectionString);

    /// <summary>
    /// The value for SlimMessageBus's <c>ConnectionString</c> setting. Its validation requires one even when
    /// <c>ClientFactory</c> builds the client, so identity connections pass the namespace; nothing else reads it while
    /// topology provisioning is off.
    /// </summary>
    public string? SettingsValue => UsesIdentity ? FullyQualifiedNamespace : ConnectionString;

    /// <summary>
    /// The connection for <paramref name="connectionName"/>. The identity is the host's own, whichever connection name
    /// is asked for, so a host that also needs Manage rights (<c>MessageBusManagement</c>) gets them from its
    /// identity's role (Azure Service Bus Data Owner) instead of a second connection string.
    /// </summary>
    public static MessageBusConnection From(IConfiguration configuration, string connectionName = "MessageBus")
    {
        var connectionString = configuration.GetConnectionString(connectionName);
        var fullyQualifiedNamespace = configuration[NamespaceKey];
        if (!string.IsNullOrWhiteSpace(fullyQualifiedNamespace) && AzureFederatedIdentity.CreateCredential(configuration) is { } credential)
        {
            return new MessageBusConnection(connectionName, connectionString, fullyQualifiedNamespace.Trim(), credential);
        }

        return new MessageBusConnection(connectionName, connectionString, null, null);
    }

    public ServiceBusClient CreateClient(ServiceBusClientOptions? options = null) => UsesIdentity
        ? new ServiceBusClient(FullyQualifiedNamespace, Credential, options ?? new ServiceBusClientOptions())
        : new ServiceBusClient(ConnectionString ?? throw new InvalidOperationException($"ConnectionStrings:{ConnectionName} is not set."), options ?? new ServiceBusClientOptions());

    public ServiceBusAdministrationClient CreateAdministrationClient() => UsesIdentity
        ? new ServiceBusAdministrationClient(FullyQualifiedNamespace, Credential)
        : new ServiceBusAdministrationClient(ConnectionString ?? throw new InvalidOperationException($"ConnectionStrings:{ConnectionName} is not set."));
}

/// <summary>SlimMessageBus wiring for <see cref="MessageBusConnection"/>.</summary>
public static class MessageBusConnectionExtensions
{
    /// <summary>Points the Service Bus provider at <paramref name="connection"/>, with the identity client factories when it uses one.</summary>
    public static SlimMessageBus.Host.AzureServiceBus.ServiceBusMessageBusSettings UseConnection(
        this SlimMessageBus.Host.AzureServiceBus.ServiceBusMessageBusSettings options, MessageBusConnection connection)
    {
        options.ConnectionString = connection.SettingsValue;
        if (connection.UsesIdentity)
        {
            options.ClientFactory = (_, _) => connection.CreateClient();
            options.AdminClientFactory = (_, _) => connection.CreateAdministrationClient();
        }

        return options;
    }
}
