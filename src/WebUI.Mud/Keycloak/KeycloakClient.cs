namespace VeloTime.WebUI.Keycloak;

public partial class KeycloakClient
{
    /// <summary>
    /// Keycloak's /realms/{realm}/account serves the account REST API only to requests that accept or send JSON; any
    /// other request goes to the account console, which answers a DELETE with 405. NSwag sets Accept only on operations
    /// with a response body, so a body-less call such as removing a consent or a linked account gets it here.
    /// </summary>
    partial void PrepareRequest(System.Net.Http.HttpClient client, System.Net.Http.HttpRequestMessage request, string url)
    {
        if (request.Headers.Accept.Count == 0)
            request.Headers.Accept.Add(System.Net.Http.Headers.MediaTypeWithQualityHeaderValue.Parse("application/json"));
    }
}
