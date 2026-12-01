using VeloTime.LiveFeed.TestApp;

if (!StreamTarget.TryParse(args, out var target, out var error))
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Usage: dotnet run --project src/LiveFeed.TestApp -- [--ignore-ssl-errors] me | coached | rider <rider-id> | squad <id,id,...>");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
if (target!.IgnoreCertificateErrors)
    Console.Error.WriteLine("WARNING: TLS certificate validation is disabled for development API and sign-in requests. Tokens and data may be exposed.");
using var http = new HttpClient(ViewerHttpHandler.Create(target.IgnoreCertificateErrors)) { Timeout = Timeout.InfiniteTimeSpan };
try
{
    var auth = new SignIn(http, Console.Out);
    var viewer = new StreamViewer(http, auth, Console.Out);
    await viewer.RunAsync(target!, stop.Token);
    return 0;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.WriteLine("Stopped.");
    return 0;
}
catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or TaskCanceledException or TimeoutException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
