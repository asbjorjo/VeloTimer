using System.Net.Security;

namespace VeloTime.LiveFeed.TestApp;

internal static class ViewerHttpHandler
{
    public static HttpClientHandler Create(bool ignoreCertificateErrors)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (ignoreCertificateErrors)
        {
            handler.ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                errors == SslPolicyErrors.None ||
                (request.RequestUri is { Scheme: "https", Port: 443 } uri &&
                 uri.Host is "auth.development.veloti.me" or "api.development.veloti.me");
        }
        return handler;
    }
}
