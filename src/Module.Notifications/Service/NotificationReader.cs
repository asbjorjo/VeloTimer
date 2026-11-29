namespace VeloTime.Module.Notifications.Service;

/// <summary>A signed-in reader, built only from a validated Keycloak token.</summary>
public sealed record NotificationReader(string Issuer, string Subject, IReadOnlyCollection<string> Roles);
