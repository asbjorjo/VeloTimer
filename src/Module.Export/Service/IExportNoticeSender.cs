namespace VeloTime.Module.Export.Service;

/// <summary>Tells a rider that a service needs reconnecting before auto-export can send again. Idempotent on the notice id.</summary>
public interface IExportNoticeSender
{
    Task SendReconnectNeededAsync(Guid noticeId, Guid userId, string provider, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>The notice text, in English and Norwegian Bokmål.</summary>
public static class ExportNotices
{
    /// <summary>How long the notice shows.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromDays(14);

    public static ((string Title, string Body) English, (string Title, string Body) NorwegianBokmal) ReconnectNeeded(string provider)
    {
        var service = provider == Interface.ExportProviders.Strava ? "Strava" : provider;
        return (
            ($"Reconnect {service} to keep sending sessions",
                $"VeloTime can no longer send your sessions to {service}: the connection was revoked or has expired. "
                + $"New sessions are not sent until you connect {service} again under Account › Security."),
            ($"Koble til {service} på nytt for å fortsette å sende økter",
                $"VeloTime kan ikke lenger sende øktene dine til {service}: tilkoblingen er trukket tilbake eller utløpt. "
                + $"Nye økter sendes ikke før du kobler til {service} igjen under Konto › Sikkerhet."));
    }
}
