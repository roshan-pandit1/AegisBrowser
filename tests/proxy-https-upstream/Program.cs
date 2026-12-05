using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AegisBrowser.Core;

var checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL " + name);
    checks++;
    Console.WriteLine($"PASS {name} utc={DateTimeOffset.UtcNow:O}");
}
var timeout = TimeSpan.FromSeconds(10);
using var stop = new CancellationTokenSource(timeout);
using var key = RSA.Create(2048);
var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var san = new SubjectAlternativeNameBuilder();
san.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(san.Build());
request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var upstreamPort = ((IPEndPoint)listener.LocalEndpoint).Port;
var origin = new TcpListener(IPAddress.Loopback, 0);
origin.Start();
var originPort = ((IPEndPoint)origin.LocalEndpoint).Port;
try
{
    // Positive canary confirms the receiver can see a direct connection.
    using (var direct = new TcpClient())
    {
        await direct.ConnectAsync(IPAddress.Loopback, originPort, stop.Token);
        using var accepted = await origin.AcceptTcpClientAsync(stop.Token);
        Check(accepted.Connected, "destination direct canary observed");
    }
    var pendingOrigin = origin.AcceptTcpClientAsync(stop.Token).AsTask();
    var acceptedUpstream = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var server = Task.Run(async () =>
    {
        using var incoming = await listener.AcceptTcpClientAsync(stop.Token);
        acceptedUpstream.SetResult();
        using var tls = new SslStream(incoming.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, stop.Token);
            var data = new byte[1];
            return await tls.ReadAsync(data, stop.Token) == 0;
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException) { return true; }
    });
    var draft = new ProxyDraft(ProxyProtocol.Https, "127.0.0.1", upstreamPort, false, null, "fixture", true);
    await using var gateway = LoopbackProxyGateway.Start(draft, [new(IPAddress.Loopback, originPort)]);
    using var client = new TcpClient();
    await client.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port, stop.Token);
    var data = Encoding.ASCII.GetBytes($"GET http://127.0.0.1:{originPort}/fixture HTTP/1.1\r\nHost: 127.0.0.1:{originPort}\r\nConnection: close\r\n\r\n");
    await client.GetStream().WriteAsync(data, stop.Token);
    var buffer = new byte[1024];
    var n = await client.GetStream().ReadAsync(buffer, stop.Token);
    await acceptedUpstream.Task.WaitAsync(stop.Token);
    Check(Encoding.ASCII.GetString(buffer, 0, n).StartsWith("HTTP/1.1 502", StringComparison.Ordinal), "untrusted upstream rejected with failure");
    Check(await server.WaitAsync(stop.Token), "upstream observed no HTTP request after untrusted handshake");
    Check(!pendingOrigin.IsCompletedSuccessfully, "destination saw no connection by failure observation");

    foreach (var malformed in new[]
    {
        "HTTP/1.1 200 OK\n\n",
        "HTTP/1.1 200 OK\r\nInvalid Header\r\n\r\n",
        "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nContent-Length: 0\r\n\r\n",
        "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n"
    })
    {
        var fake = new TcpListener(IPAddress.Loopback, 0);
        fake.Start();
        try
        {
            var fakePort = ((IPEndPoint)fake.LocalEndpoint).Port;
            var fakeServer = Task.Run(async () =>
            {
                using var incoming = await fake.AcceptTcpClientAsync(stop.Token);
                var transport = incoming.GetStream();
                var b = new byte[1];
                var state = 0;
                while (state < 4)
                {
                    await transport.ReadExactlyAsync(b, stop.Token);
                    state = b[0] == (state % 2 == 0 ? (byte)'\r' : (byte)'\n') ? state + 1 : 0;
                }
                await transport.WriteAsync(Encoding.ASCII.GetBytes(malformed), stop.Token);
            });
            var http = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", fakePort, false, null, "fixture", true);
            await using var tunnelGateway = LoopbackProxyGateway.Start(http, [new(IPAddress.Loopback, originPort)]);
            using var tunnelClient = new TcpClient();
            await tunnelClient.ConnectAsync(tunnelGateway.Endpoint.Address, tunnelGateway.Endpoint.Port, stop.Token);
            await tunnelClient.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{originPort} HTTP/1.1\r\nHost: 127.0.0.1:{originPort}\r\n\r\n"), stop.Token);
            var response = new byte[1024];
            var bytes = await tunnelClient.GetStream().ReadAsync(response, stop.Token);
            Check(Encoding.ASCII.GetString(response, 0, bytes).StartsWith("HTTP/1.1 502", StringComparison.Ordinal), "malformed CONNECT rejected");
            await fakeServer;
        }
        finally { fake.Stop(); }
    }
    Console.WriteLine($"HTTPS_UPSTREAM_CHECKS={checks}");
}
finally
{
    listener.Stop();
    origin.Stop();
}
