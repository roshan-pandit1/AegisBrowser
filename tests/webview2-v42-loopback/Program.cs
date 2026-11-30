using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AegisBrowser;

// Loopback-only fixture checks. Running this executable creates live TCP/TLS
// listeners; compile alone does not constitute a runtime result.
var checks = 0;
void Check(bool value) { checks++; if (!value) throw new InvalidOperationException("Fixture check failed: " + checks); }
static string ExceptionType(Exception ex) => ex switch
{
    AuthenticationException => nameof(AuthenticationException),
    SocketException => nameof(SocketException),
    IOException => nameof(IOException),
    OperationCanceledException => nameof(OperationCanceledException),
    ObjectDisposedException => nameof(ObjectDisposedException),
    System.ComponentModel.Win32Exception => "Win32Exception",
    _ => "Other"
};
try
{
var fixture = new WebView2LoopbackFixture();
Func<bool>? ownKeyProbe = null;
bool? ownKeyWasPresent = null;
try
{
try
{
    ownKeyProbe = fixture.CaptureOwnKeyExistenceProbe();
    if (ownKeyProbe is not null) ownKeyWasPresent = ownKeyProbe();
}
catch (CryptographicException) { ownKeyProbe = null; }
Check(fixture.HttpUri.Scheme == "http" && fixture.HttpUri.Host == "127.0.0.1");
Check(fixture.HttpsUri.Scheme == "https" && fixture.HttpsUri.Host == "127.0.0.1");
Check(fixture.HttpUri.Port > 0 && fixture.HttpsUri.Port > 0 && fixture.HttpUri.Port != fixture.HttpsUri.Port);
Check(fixture.Snapshot() is { HttpAccepted: 0, HttpsAccepted: 0, HttpRequests: 0, HttpsRequests: 0 });

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
using (var client = new TcpClient())
{
    await client.ConnectAsync(IPAddress.Loopback, fixture.HttpUri.Port, deadline.Token);
    using var stream = client.GetStream();
    var request = Encoding.ASCII.GetBytes("GET " + fixture.HttpUri.AbsolutePath + " HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
    await stream.WriteAsync(request, deadline.Token);
    using var reader = new StreamReader(stream, Encoding.UTF8);
    var response = await reader.ReadToEndAsync(deadline.Token);
    Check(response.StartsWith("HTTP/1.1 200 OK\r\n", StringComparison.Ordinal));
    Check(response.Contains("<title>Aegis loopback fixture</title>", StringComparison.Ordinal));
}
var http = fixture.Snapshot();
Check(http.HttpAccepted == 1 && http.HttpRequests == 1 && http.HttpsRequests == 0 && http.HttpUnexpectedRequests == 0);

using (var client = new TcpClient())
{
    await client.ConnectAsync(IPAddress.Loopback, fixture.HttpUri.Port, deadline.Token);
    using var stream = client.GetStream();
    await stream.WriteAsync(Encoding.ASCII.GetBytes("GET /not-the-fixture HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"), deadline.Token);
    using var reader = new StreamReader(stream, Encoding.UTF8);
    Check((await reader.ReadToEndAsync(deadline.Token)).StartsWith("HTTP/1.1 404 Not Found\r\n", StringComparison.Ordinal));
}
Check(fixture.Snapshot() is { HttpAccepted: 2, HttpRequests: 1, HttpUnexpectedRequests: 1 });

var tlsTerminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
void ObserveTlsTerminal()
{
    if (fixture.Snapshot().TlsEvents.Any(e => e.Kind is WebView2LoopbackFixture.TlsEventKind.HandshakeSucceeded or WebView2LoopbackFixture.TlsEventKind.HandshakeFailed))
        tlsTerminal.TrySetResult();
}
fixture.Changed += ObserveTlsTerminal;
try
{
    using var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, fixture.HttpsUri.Port, deadline.Token);
    var validationObserved = false;
    var policyErrors = SslPolicyErrors.None;
    // Observe the platform's validation result without accepting any error.
    // This returns true only where the default decision would also be true.
    using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false, (_, _, _, errors) =>
    {
        validationObserved = true;
        policyErrors = errors;
        return errors == SslPolicyErrors.None;
    });
    var rejected = false;
    Exception? clientFailure = null;
    try { await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" }, deadline.Token); }
    catch (AuthenticationException ex) { rejected = true; clientFailure = ex; }
    catch (IOException ex) { rejected = true; clientFailure = ex; }
    ObserveTlsTerminal();
    var terminalObserved = false;
    try { await tlsTerminal.Task.WaitAsync(deadline.Token); terminalObserved = true; }
    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
    var server = fixture.Snapshot();
    Console.WriteLine("TLS_CLIENT_OBSERVATION " + JsonSerializer.Serialize(new
    {
        timestampUtc = DateTimeOffset.UtcNow,
        rejected,
        validationObserved,
        policyErrors = policyErrors.ToString(),
        errorType = clientFailure is null ? null : ExceptionType(clientFailure),
        errorHResult = clientFailure?.HResult,
        innerType = clientFailure?.InnerException is { } inner ? ExceptionType(inner) : null,
        innerHResult = clientFailure?.InnerException?.HResult,
        serverEvents = server.TlsEvents,
        terminalObserved,
        server.TlsEventsTruncated
    }));
    // An unrelated transport exception must not be presented as validation.
    Check(rejected && validationObserved && (policyErrors & SslPolicyErrors.RemoteCertificateChainErrors) != 0);
    Check(terminalObserved);
}
finally { fixture.Changed -= ObserveTlsTerminal; }
var tlsObservation = fixture.Snapshot();
Check(tlsObservation is { HttpsAccepted: 1, HttpsRequests: 0, TlsEventsTruncated: false });
Check(tlsObservation.TlsEvents.Any(e => e is { ConnectionId: 1, Kind: WebView2LoopbackFixture.TlsEventKind.Accepted }));
Check(tlsObservation.TlsEvents.Any(e => e.ConnectionId == 1 && e.Kind is WebView2LoopbackFixture.TlsEventKind.HandshakeSucceeded or WebView2LoopbackFixture.TlsEventKind.HandshakeFailed));
}
finally { await fixture.DisposeAsync(); }
try
{
    if (ownKeyProbe is not null && ownKeyWasPresent == true)
        Console.WriteLine(ownKeyProbe() ? "INCONCLUSIVE: fixture CNG key remains visible after disposal" :
            "PASS: the fixture's own previously visible CNG key is absent after disposal");
    else Console.WriteLine("INCONCLUSIVE: fixture CNG key identity or positive control unavailable");
}
catch (CryptographicException) { Console.WriteLine("INCONCLUSIVE: fixture CNG key presence could not be queried"); }
Console.WriteLine($"PASS: {checks} controlled loopback fixture checks; no certificate trust was changed");
}
catch (Exception ex)
{
    // A failed assertion is an ordinary nonzero test outcome, not an unhandled
    // process crash or a reason to hide the failure. Do not print exception text.
    Console.Error.WriteLine($"FAILED: controlled loopback fixture check={checks} errorType={ExceptionType(ex)} hresult=0x{ex.HResult:X8}");
    Environment.ExitCode = 1;
}
