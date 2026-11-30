using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AegisBrowser;

// Qualification-only fixture. It never installs trust, changes TLS validation,
// writes or logs exported keys, contacts another host, or admits an arbitrary destination.
// Its counters describe this listener only, not OS-wide network behavior.
internal sealed class WebView2LoopbackFixture : IAsyncDisposable
{
    private const int MaxHeaderBytes = 8192;
    private const int MaxConnectionsPerListener = 64;
    private static readonly TimeSpan ConnectionDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShutdownDeadline = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource stopping = new();
    private readonly SemaphoreSlim disposalGate = new(1, 1);
    // The accepted-client cap bounds this collection. Keep completed tasks so
    // an unexpected handler failure is still observed during shutdown.
    private readonly ConcurrentBag<Task> clients = new();
    private readonly ConcurrentQueue<TlsEvent> tlsEvents = new();
    private readonly X509Certificate2 certificate;
    private readonly TcpListener http;
    private readonly TcpListener https;
    private readonly Task[] listeners;
    private readonly string httpPath;
    private readonly string httpsPath;
    private int httpAccepted, httpsAccepted, httpRequests, httpsRequests, httpUnexpected, httpsUnexpected, tlsCompleted, tlsFailed, tlsEventsTruncated;
    private long nextTlsEvent;
    private bool disposed;

    internal enum TlsEventKind { Accepted, HandshakeSucceeded, HandshakeFailed }
    internal enum TlsErrorKind { Authentication, Io, Socket, Cancelled, Disposed, Win32, Other }
    internal sealed record TlsEvent(long Sequence, int ConnectionId, DateTimeOffset TimestampUtc,
        TlsEventKind Kind, TlsErrorKind? ErrorKind, int? ErrorHResult,
        TlsErrorKind? InnerKind, int? InnerHResult, int? SocketErrorCode,
        string? ErrorTypeName, string? InnerTypeName, int? NativeErrorCode);
    internal sealed record Observation(int HttpAccepted, int HttpsAccepted, int HttpRequests,
        int HttpsRequests, int HttpUnexpectedRequests, int HttpsUnexpectedRequests,
        int TlsHandshakesCompleted, int TlsHandshakesFailed, TlsEvent[] TlsEvents, bool TlsEventsTruncated);

    internal Uri HttpUri { get; }
    internal Uri HttpsUri { get; }
    // Notifications are informational and must never determine a response or
    // make the listener fail. Subscribers must marshal any UI work themselves.
    internal event Action? Changed;
    private void Notify() { try { Changed?.Invoke(); } catch (Exception) { } }
    internal Observation Snapshot() => new(Volatile.Read(ref httpAccepted), Volatile.Read(ref httpsAccepted),
        Volatile.Read(ref httpRequests), Volatile.Read(ref httpsRequests),
        Volatile.Read(ref httpUnexpected), Volatile.Read(ref httpsUnexpected),
        Volatile.Read(ref tlsCompleted), Volatile.Read(ref tlsFailed),
        tlsEvents.ToArray().OrderBy(e => e.Sequence).ToArray(), Volatile.Read(ref tlsEventsTruncated) != 0);

    private static TlsErrorKind ErrorKind(Exception ex) => ex switch
    {
        AuthenticationException => TlsErrorKind.Authentication,
        SocketException => TlsErrorKind.Socket,
        IOException => TlsErrorKind.Io,
        OperationCanceledException => TlsErrorKind.Cancelled,
        ObjectDisposedException => TlsErrorKind.Disposed,
        System.ComponentModel.Win32Exception => TlsErrorKind.Win32,
        _ => TlsErrorKind.Other
    };

    private static string ErrorTypeName(Exception ex) => ex switch
    {
        AuthenticationException => nameof(AuthenticationException),
        SocketException => nameof(SocketException),
        IOException => nameof(IOException),
        OperationCanceledException => nameof(OperationCanceledException),
        ObjectDisposedException => nameof(ObjectDisposedException),
        System.ComponentModel.Win32Exception => "Win32Exception",
        _ => "Other"
    };

    private void RecordTls(int connectionId, TlsEventKind kind, Exception? error = null)
    {
        // At most 64 accepted connections and one terminal event per connection.
        if (connectionId > MaxConnectionsPerListener) { Interlocked.Exchange(ref tlsEventsTruncated, 1); return; }
        var inner = error?.InnerException;
        int? socketCode = null;
        int? nativeCode = null;
        var cursor = error;
        for (var depth = 0; depth < 8 && cursor is not null; depth++, cursor = cursor.InnerException)
        {
            if (cursor is SocketException socket && socketCode is null) socketCode = (int)socket.SocketErrorCode;
            if (cursor is System.ComponentModel.Win32Exception native && nativeCode is null) nativeCode = native.NativeErrorCode;
        }
        tlsEvents.Enqueue(new(Interlocked.Increment(ref nextTlsEvent), connectionId, DateTimeOffset.UtcNow, kind,
            error is null ? null : ErrorKind(error), error?.HResult,
            inner is null ? null : ErrorKind(inner), inner?.HResult, socketCode,
            error is null ? null : ErrorTypeName(error), inner is null ? null : ErrorTypeName(inner), nativeCode));
    }

    internal WebView2LoopbackFixture()
    {
        var id = Guid.NewGuid().ToString("N");
        httpPath = "/aegis-v42-http-" + id;
        httpsPath = "/aegis-v42-https-" + id;
        using var sourceKey = RSA.Create(2048);
        X509Certificate2? cert = null;
        TcpListener? httpListener = null, httpsListener = null;
        try
        {
            var request = new CertificateRequest("CN=AegisBrowser synthetic loopback", sourceKey,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            using (var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(30)))
            {
                // Schannel needs an imported user-keyset certificate on this
                // runtime. The PKCS#12 bytes are never written or logged and
                // are cleared regardless of import success. User-keyset key
                // residue must be checked separately in a disposable account.
                var encoded = generated.Export(X509ContentType.Pfx);
                try { cert = X509CertificateLoader.LoadPkcs12(encoded, (string?)null, X509KeyStorageFlags.UserKeySet); }
                finally { CryptographicOperations.ZeroMemory(encoded); }
            }
            httpListener = new TcpListener(IPAddress.Loopback, 0);
            httpsListener = new TcpListener(IPAddress.Loopback, 0);
            httpListener.Start();
            httpsListener.Start();
            var httpPort = ((IPEndPoint)httpListener.LocalEndpoint).Port;
            var httpsPort = ((IPEndPoint)httpsListener.LocalEndpoint).Port;
            HttpUri = new Uri($"http://127.0.0.1:{httpPort}{httpPath}");
            HttpsUri = new Uri($"https://127.0.0.1:{httpsPort}{httpsPath}");
            certificate = cert;
            http = httpListener;
            https = httpsListener;
            listeners = [AcceptAsync(http, false), AcceptAsync(https, true)];
        }
        catch
        {
            httpListener?.Stop();
            httpsListener?.Stop();
            cert?.Dispose();
            stopping.Dispose();
            disposalGate.Dispose();
            throw;
        }
    }

    private async Task AcceptAsync(TcpListener listener, bool tls)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stopping.Token).ConfigureAwait(false);
                var count = tls ? Interlocked.Increment(ref httpsAccepted) : Interlocked.Increment(ref httpAccepted);
                if (tls) RecordTls(count, TlsEventKind.Accepted);
                Notify();
                if (count > MaxConnectionsPerListener) { client.Dispose(); continue; }
                clients.Add(ServeAsync(client, tls, tls ? count : 0));
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (SocketException) when (stopping.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { }
    }

    private async Task ServeAsync(TcpClient client, bool tls, int tlsConnectionId)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token))
        {
            timeout.CancelAfter(ConnectionDeadline);
            var tlsOutcomeRecorded = false;
            try
            {
                using var network = client.GetStream();
                if (tls)
                {
                    using var secure = new SslStream(network, leaveInnerStreamOpen: true);
                    try
                    {
                        await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = certificate,
                            ClientCertificateRequired = false
                        }, timeout.Token).ConfigureAwait(false);
                        Interlocked.Increment(ref tlsCompleted);
                        RecordTls(tlsConnectionId, TlsEventKind.HandshakeSucceeded);
                        tlsOutcomeRecorded = true;
                        Notify();
                    }
                    catch (Exception ex) when (ex is AuthenticationException or IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                    {
                        Interlocked.Increment(ref tlsFailed);
                        RecordTls(tlsConnectionId, TlsEventKind.HandshakeFailed, ex);
                        tlsOutcomeRecorded = true;
                        Notify();
                        return;
                    }
                    await RespondAsync(secure, httpsPath, true, timeout.Token).ConfigureAwait(false);
                }
                else await RespondAsync(network, httpPath, false, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                if (tls && !tlsOutcomeRecorded)
                {
                    Interlocked.Increment(ref tlsFailed);
                    RecordTls(tlsConnectionId, TlsEventKind.HandshakeFailed, ex);
                    Notify();
                }
            }
        }
    }

    private async Task RespondAsync(Stream stream, string expectedPath, bool tls, CancellationToken cancellationToken)
    {
        var bytes = new byte[MaxHeaderBytes];
        var used = 0;
        while (used < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(used, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0) return;
            used += read;
            if (used >= 4 && bytes[used - 4] == 13 && bytes[used - 3] == 10 && bytes[used - 2] == 13 && bytes[used - 1] == 10) break;
        }
        if (used == bytes.Length) return;
        var firstLineEnd = Array.IndexOf(bytes, (byte)13, 0, used);
        if (firstLineEnd < 0) return;
        var firstLine = Encoding.ASCII.GetString(bytes, 0, firstLineEnd);
        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return;
        var valid = firstLine == "GET " + expectedPath + " HTTP/1.1" || firstLine == "GET " + expectedPath + " HTTP/1.0";
        if (valid)
        {
            if (tls) Interlocked.Increment(ref httpsRequests); else Interlocked.Increment(ref httpRequests);
            Notify();
        }
        else
        {
            if (tls) Interlocked.Increment(ref httpsUnexpected); else Interlocked.Increment(ref httpUnexpected);
            Notify();
        }
        var body = Encoding.UTF8.GetBytes(valid ? "<!doctype html><title>Aegis loopback fixture</title><p>Synthetic fixture</p>" : "Not found");
        var header = Encoding.ASCII.GetBytes("HTTP/1.1 " + (valid ? "200 OK" : "404 Not Found") +
            "\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; base-uri 'none'; form-action 'none'\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await disposalGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            stopping.Cancel();
            http.Stop();
            https.Stop();
            // If cancellation fails to drain the server, retain key/certificate
            // ownership so disposal can be retried; do not pretend cleanup passed.
            Exception? failure = null;
            try { await Task.WhenAll(listeners).WaitAsync(ShutdownDeadline).ConfigureAwait(false); }
            catch (TimeoutException) { throw; }
            catch (Exception ex) { failure = ex; }
            try { await Task.WhenAll(clients.ToArray()).WaitAsync(ShutdownDeadline).ConfigureAwait(false); }
            catch (TimeoutException) { throw; }
            catch (Exception ex) { failure = failure is null ? ex : new AggregateException(failure, ex); }
            certificate.Dispose();
            stopping.Dispose();
            disposed = true;
            if (failure is not null) throw new InvalidOperationException("A loopback fixture task failed.", failure);
        }
        finally { disposalGate.Release(); }
    }
}
