using VeloTime.Module.Statistics.Interface;

namespace VeloTime.Module.Statistics.Client;

/// <summary>
/// Marks requests that carry no token as made for a signed-out visitor (<see cref="StatisticsCallers.OutsideHeader"/>).
/// Register it after the access token handler, which must already have run.
/// </summary>
public sealed class SignedOutCallerHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove(StatisticsCallers.OutsideHeader);
        if (request.Headers.Authorization is null) request.Headers.Add(StatisticsCallers.OutsideHeader, "true");
        return base.SendAsync(request, cancellationToken);
    }
}
