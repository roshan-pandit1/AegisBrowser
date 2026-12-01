using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AegisBrowser.Core;

public enum ExperimentalProxyProbeOutcome
{
    ResponseObserved,
    ProxyFailure,
    Unavailable,
    Timeout,
    Cancelled,
    InvalidResponse
}

/// <summary>
/// Sanitized observation of one loopback gateway request. A successful HTTP
/// response does not prove which endpoint generated it, route correctness,
/// authentication, destination receipt, or OS network containment.
/// </summary>
public readonly record struct ExperimentalProxyProbeResult(ExperimentalProxyProbeOutcome Outcome, int? HttpStatus);

/// <summary>
/// Issues one fixed GET through an already running experimental gateway. The
/// gateway enforces its own destination allowlist. No destination DNS lookup,
/// credentials, response body, URL or exception message is exposed here.
/// A caller must use an independent fixture observer for route verification.
/// </summary>
public static class ExperimentalProxyHealthProbe
{
    private const int MaxStatusLineBytes = 1024;

    public static async Task<ExperimentalProxyProbeResult> CheckAsync(LoopbackProxyGateway gateway,
        IPEndPoint destination, TimeSpan deadline, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(destination);
        if (!IPAddress.IsLoopback(destination.Address) || destination.Port is < 1 or > 65535)
            throw new ArgumentException("A literal loopback destination is required.", nameof(destination));
        if (deadline < TimeSpan.FromMilliseconds(100) || deadline > TimeSpan.FromSeconds(60))
            throw new ArgumentOutOfRangeException(nameof(deadline));
        if (cancellation.IsCancellationRequested) return new(ExperimentalProxyProbeOutcome.Cancelled, null);
        if (!gateway.IsRunning) return new(ExperimentalProxyProbeOutcome.Unavailable, null);
        var endpoint = gateway.Endpoint;
        if (!IPAddress.IsLoopback(endpoint.Address) || endpoint.Port is < 1 or > 65535 || endpoint.Equals(destination))
            return new(ExperimentalProxyProbeOutcome.Unavailable, null);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(deadline);
        try
        {
            using var client = new TcpClient(endpoint.AddressFamily);
            await client.ConnectAsync(endpoint.Address, endpoint.Port, timeout.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            // UriBuilder canonicalizes default port and brackets IPv6 literals,
            // matching the gateway's strict absolute-form/Host parser.
            var uri = new UriBuilder(Uri.UriSchemeHttp, destination.Address.ToString(), destination.Port, "/").Uri;
            var request = Encoding.ASCII.GetBytes($"GET {uri.AbsoluteUri} HTTP/1.1\r\nHost: {uri.Authority}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            var line = new byte[MaxStatusLineBytes];
            var used = 0;
            while (used < line.Length)
            {
                var count = await stream.ReadAsync(line.AsMemory(used, 1), timeout.Token).ConfigureAwait(false);
                if (count == 0) return new(ExperimentalProxyProbeOutcome.InvalidResponse, null);
                used++;
                if (used >= 2 && line[used - 2] == (byte)'\r' && line[used - 1] == (byte)'\n') break;
                if (line[used - 1] is < 32 or > 126 && line[used - 1] != (byte)'\r')
                    return new(ExperimentalProxyProbeOutcome.InvalidResponse, null);
            }
            if (used < 2 || line[used - 2] != (byte)'\r' || line[used - 1] != (byte)'\n')
                return new(ExperimentalProxyProbeOutcome.InvalidResponse, null);
            var parts = Encoding.ASCII.GetString(line, 0, used - 2).Split(' ', 3, StringSplitOptions.None);
            if (parts.Length < 2 || parts[0] is not ("HTTP/1.0" or "HTTP/1.1") ||
                parts[1].Length != 3 || parts[1].Any(c => !char.IsAsciiDigit(c)) ||
                !int.TryParse(parts[1], out var status) || status is < 200 or > 599)
                return new(ExperimentalProxyProbeOutcome.InvalidResponse, null);
            // The gateway synthesizes 502 for many failures, including but not
            // limited to rejected authentication. Do not attribute the cause.
            return status == 502
                ? new(ExperimentalProxyProbeOutcome.ProxyFailure, status)
                : new(ExperimentalProxyProbeOutcome.ResponseObserved, status);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { return new(ExperimentalProxyProbeOutcome.Cancelled, null); }
        catch (OperationCanceledException)
        { return new(ExperimentalProxyProbeOutcome.Timeout, null); }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        { return new(ExperimentalProxyProbeOutcome.Unavailable, null); }
    }
}
