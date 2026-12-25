namespace VeloTime.WebUI.Mud;

internal static class ForwardedHeadersHosting
{
    /// <summary>
    /// Reads the scheme and the visitor's address from the gateway's headers, exactly once. With
    /// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> the host already adds the middleware. A second one would take the next
    /// entry of <c>X-Forwarded-For</c>, which the visitor wrote, so anyone could claim an address that may open an info screen.
    /// </summary>
    internal static void UseForwardedHeadersOnce(this WebApplication app)
    {
        if (!string.Equals(app.Configuration["FORWARDEDHEADERS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase))
            app.UseForwardedHeaders();
    }
}
