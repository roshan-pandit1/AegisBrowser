using System.Collections.Concurrent;
using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace AegisBrowser.Core;

/// <summary>Disposable synthetic upstream credentials; never persisted or logged. The type name is retained for compatibility.</summary>
public sealed class Socks5FixtureCredentials : IDisposable
{
    private readonly object gate = new();
    private byte[]? username;
    private byte[]? password;

    public Socks5FixtureCredentials(byte[] username, byte[] password)
    {
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);
        if (username.Length is < 1 or > 255 || password.Length is < 1 or > 255)
            throw new ArgumentException("SOCKS credentials must each contain 1 to 255 bytes.");
        this.username = username.ToArray();
        this.password = password.ToArray();
    }

    internal (byte[] Username, byte[] Password) Copy()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(username is null || password is null, this);
            return (username.ToArray(), password.ToArray());
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (username is not null) CryptographicOperations.ZeroMemory(username);
            if (password is not null) CryptographicOperations.ZeroMemory(password);
            username = null;
            password = null;
        }
    }
}

/// <summary>
/// In-memory credentials bound to a particular saved configuration revision.
/// The caller is responsible for obtaining the material from the vault only
/// after verifying the configuration against its active profile lease.
/// </summary>
public sealed class ProxyBoundCredentials : IDisposable
{
    private readonly Guid profileId, proxyId, credentialId;
    private readonly long revision;
    private readonly ProxyProtocol protocol;
    private readonly string host;
    private readonly int port;
    internal Socks5FixtureCredentials Material { get; }

    public ProxyBoundCredentials(ProxyConfiguration configuration, byte[] username, byte[] password)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ProxyValidation.Validate(configuration.Settings);
        if (configuration.Id == Guid.Empty || configuration.ProfileId == Guid.Empty || configuration.Revision < 1 ||
            !configuration.Settings.AuthenticationRequired || configuration.Settings.CredentialId is not Guid id || id == Guid.Empty)
            throw new ArgumentException("An authenticated saved configuration is required.", nameof(configuration));
        profileId = configuration.ProfileId;
        proxyId = configuration.Id;
        credentialId = id;
        revision = configuration.Revision;
        protocol = configuration.Settings.Protocol;
        host = configuration.Settings.Host;
        port = configuration.Settings.Port;
        Material = new Socks5FixtureCredentials(username, password);
    }

    internal bool Matches(ProxyConfiguration configuration) =>
        profileId == configuration.ProfileId && proxyId == configuration.Id && revision == configuration.Revision &&
        credentialId == configuration.Settings.CredentialId && protocol == configuration.Settings.Protocol &&
        string.Equals(host, configuration.Settings.Host, StringComparison.Ordinal) && port == configuration.Settings.Port;

    public void Dispose() => Material.Dispose();
}

public enum GatewayRoutingMode { FailClosed = 0, Direct = 1, Upstream = 2 }

public sealed record ProfileProxyStatus(
    GatewayRoutingMode Mode,
    ProxyProtocol Protocol,
    string ProxyModeText,
    string StatusBarLabel,
    string ProxyBoundaryText,
    string? ErrorMessage = null)
{
    public bool IsActiveProxy => Mode == GatewayRoutingMode.Upstream;
    public bool IsFailClosed => Mode == GatewayRoutingMode.FailClosed;

    public static ProfileProxyStatus BrowserDefaults() => new(
        GatewayRoutingMode.Direct,
        ProxyProtocol.Direct,
        "Browser defaults",
        "Proxy: Browser defaults |",
        "Per-profile local loopback gateway pass-through (no OS kill switch; real-time proxy switching ready)");

    public static ProfileProxyStatus DeveloperCliOverride() => new(
        GatewayRoutingMode.Upstream,
        ProxyProtocol.Http,
        "Standard application proxy — no OS kill switch",
        "Standard application proxy — no OS kill switch |",
        "CLI --dev-proxy-url loopback gateway (fail-closed 502 on upstream failure; no OS kill switch)");

    public static ProfileProxyStatus ActiveUpstream(ProxyProtocol protocol, string host, int port)
    {
        var scheme = protocol switch
        {
            ProxyProtocol.Http => "HTTP",
            ProxyProtocol.Https => "HTTPS",
            ProxyProtocol.Socks5 => "SOCKS5h",
            _ => protocol.ToString()
        };
        var endpoint = host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
        return new(
            GatewayRoutingMode.Upstream,
            protocol,
            $"Standard application proxy — no OS kill switch ({scheme} {endpoint})",
            $"Standard application proxy — no OS kill switch ({scheme} {endpoint}) |",
            "Per-profile local loopback gateway (fail-closed 502 on upstream failure; no OS kill switch)");
    }

    public static ProfileProxyStatus FailClosedError(ProxyProtocol protocol, string errorMessage) => new(
        GatewayRoutingMode.FailClosed,
        protocol,
        "Standard application proxy — fail-closed error (traffic blocked)",
        "Standard application proxy — fail-closed (traffic blocked) |",
        "Fail-closed: local loopback gateway blocking all traffic (502 Bad Gateway) until proxy error is resolved",
        errorMessage);
}

/// <summary>
/// Experimental loopback-only upstream gateway for controlled fixtures.
/// It is not an authorization or operating-system network boundary. Any local
/// process able to connect may use it for the explicitly approved endpoints.
/// </summary>
public sealed class LoopbackProxyGateway : IAsyncDisposable
{
    // Only for a test-owned upstream that explicitly maps this reserved name
    // to the approved loopback fixture. The gateway never resolves it locally.
    public const string ControlledFixtureHostname = "aegis-proxy-fixture.invalid";
    // These are shared connection observations, never a result for a specific
    // caller. An HTTP 407 does not establish which peer generated it.
    public enum Failure { None, AuthenticationRejected, Timeout, InvalidMessage, TransportError, Http407Observed }
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxHeaderCount = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static readonly string[] StrippedProxyRevealHeaderNames =
    [
        "Proxy-Authorization",
        "Proxy-Connection",
        "X-Forwarded-For",
        "Via",
        "Forwarded",
        "X-Real-IP"
    ];

    public static bool IsStrippedProxyRevealHeader(ReadOnlySpan<char> headerName)
    {
        var trimmed = headerName.Trim();
        return trimmed.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("X-Forwarded-For", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Via", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("X-Real-IP", StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeOutboundHeaderBlock(string rawHeader, bool isConnect, bool isUpgrade)
    {
        ArgumentNullException.ThrowIfNull(rawHeader);
        var lines = rawHeader.Split("\r\n", StringSplitOptions.None);
        if (lines.Length < 3)
            throw new InvalidDataException("Invalid HTTP header block.");

        var keptLines = new List<string>(lines.Length) { lines[0] };
        var enforceConnectionClose = !isConnect && !isUpgrade;
        var connectionWritten = false;

        foreach (var line in lines.Skip(1).Take(lines.Length - 3))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            var name = line.AsSpan(0, colon);
            if (IsStrippedProxyRevealHeader(name))
                continue;

            if (enforceConnectionClose && name.Trim().Equals("Connection", StringComparison.OrdinalIgnoreCase))
            {
                if (!connectionWritten)
                {
                    // Replace Connection in-place to preserve native Chromium/Edge header ordering.
                    keptLines.Add("Connection: close");
                    connectionWritten = true;
                }
                continue;
            }

            keptLines.Add(line);
        }

        if (enforceConnectionClose && !connectionWritten)
            keptLines.Add("Connection: close");

        return string.Join("\r\n", keptLines) + "\r\n\r\n";
    }
    private readonly TcpListener listener;
    private readonly IPEndPoint upstream;
    private readonly ProxyProtocol protocol;
    private readonly byte[]? username;
    private readonly byte[]? password;
    private readonly HashSet<IPEndPoint> destinations;
    private readonly int? controlledHostnamePort;
    private readonly bool developerMode;
    private readonly bool allowRouteHotSwap;
    private readonly object routeGate = new();
    private GatewayRoute? currentRoute;
    private readonly TimeSpan handshakeTimeout;
    private readonly TimeSpan idleTimeout;
    private readonly CancellationTokenSource stopping = new();
    private readonly SemaphoreSlim slots;
    private readonly ConcurrentDictionary<long, Task> connections = new();
    private readonly Task acceptLoop;
    private readonly object disposeLock = new();
    private Task? disposeTask;
    private long nextConnection;
    private int disposed;
    private int available = 1;
    private int listenerFault;
    private int lastFailure;
    private string? lastUpstreamError;

    private sealed class GatewayRoute
    {
        private readonly object credentialGate = new();
        private readonly CancellationTokenSource routeCancellation;
        private byte[]? username;
        private byte[]? password;
        private bool retired;
        private int refCount = 1;

        public GatewayRoutingMode Mode { get; }
        public ProxyProtocol Protocol { get; }
        public IPEndPoint? Upstream { get; }
        public string? TlsTargetHost { get; }
        public CancellationToken CancellationToken => routeCancellation.Token;
        public bool IsRetired { get { lock (credentialGate) return retired; } }

        private GatewayRoute(CancellationToken stoppingToken, GatewayRoutingMode mode, ProxyProtocol protocol,
            IPEndPoint? upstream, string? tlsTargetHost, byte[]? username, byte[]? password)
        {
            Mode = mode;
            Protocol = protocol;
            Upstream = upstream;
            TlsTargetHost = tlsTargetHost;
            this.username = username;
            this.password = password;
            routeCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        }

        public static GatewayRoute CreateFailClosed(CancellationToken stoppingToken) =>
            new(stoppingToken, GatewayRoutingMode.FailClosed, ProxyProtocol.Direct, null, null, null, null);

        public static GatewayRoute CreateDirect(CancellationToken stoppingToken) =>
            new(stoppingToken, GatewayRoutingMode.Direct, ProxyProtocol.Direct, null, null, null, null);

        public static GatewayRoute CreateUpstream(CancellationToken stoppingToken, ProxyProtocol protocol,
            IPEndPoint upstream, (byte[] Username, byte[] Password)? credentials, string? tlsTargetHost) =>
            new(stoppingToken, GatewayRoutingMode.Upstream, protocol, upstream, tlsTargetHost, credentials?.Username, credentials?.Password);

        public void AddRef() => Interlocked.Increment(ref refCount);

        public void Release()
        {
            if (Interlocked.Decrement(ref refCount) == 0)
                routeCancellation.Dispose();
        }

        public void RetireAndRelease()
        {
            lock (credentialGate)
            {
                retired = true;
                if (username is not null) { CryptographicOperations.ZeroMemory(username); username = null; }
                if (password is not null) { CryptographicOperations.ZeroMemory(password); password = null; }
            }
            try { routeCancellation.Cancel(); }
            catch (ObjectDisposedException) { }
            Release();
        }

        public (byte[] Username, byte[] Password)? CopyCredentialsOrNull()
        {
            lock (credentialGate)
            {
                if (retired) throw new OperationCanceledException();
                if (username is null || password is null) return null;
                return (username.ToArray(), password.ToArray());
            }
        }
    }

    private LoopbackProxyGateway(IPEndPoint upstream, ProxyProtocol protocol, HashSet<IPEndPoint> destinations, int connectionLimit,
        TimeSpan handshakeTimeout, TimeSpan idleTimeout, (byte[] Username, byte[] Password)? credentials, int? controlledHostnamePort,
        IPAddress listenAddress, bool developerMode = false, string? developerTlsHost = null, bool standardProfileDynamic = false)
    {
        this.upstream = upstream;
        this.protocol = protocol;
        username = developerMode ? null : credentials?.Username;
        password = developerMode ? null : credentials?.Password;
        this.destinations = destinations;
        this.controlledHostnamePort = controlledHostnamePort;
        this.developerMode = developerMode;
        allowRouteHotSwap = standardProfileDynamic;
        this.handshakeTimeout = handshakeTimeout;
        this.idleTimeout = idleTimeout;
        slots = new SemaphoreSlim(connectionLimit, connectionLimit);
        listener = new TcpListener(listenAddress, 0);
        if (listenAddress.AddressFamily == AddressFamily.InterNetworkV6) listener.Server.DualMode = false;
        listener.Start(connectionLimit);
        Endpoint = (IPEndPoint)listener.LocalEndpoint;
        if (!standardProfileDynamic && (upstream.Equals(Endpoint) || destinations.Contains(Endpoint) || destinations.Contains(upstream) ||
            (controlledHostnamePort is int hostnamePort && (hostnamePort == upstream.Port || hostnamePort == Endpoint.Port))))
        {
            listener.Stop();
            slots.Dispose();
            stopping.Dispose();
            if (credentials is { } c)
            {
                CryptographicOperations.ZeroMemory(c.Username);
                CryptographicOperations.ZeroMemory(c.Password);
            }
            throw new ArgumentException("A proxy route cannot point to the gateway or its upstream.");
        }
        if (developerMode)
        {
            if (standardProfileDynamic)
            {
                currentRoute = GatewayRoute.CreateFailClosed(stopping.Token);
                lastUpstreamError = "502 Bad Gateway (proxy fail-closed)";
            }
            else
            {
                currentRoute = GatewayRoute.CreateUpstream(stopping.Token, protocol, upstream, credentials, developerTlsHost);
            }
        }
        acceptLoop = AcceptAsync();
    }

    public IPEndPoint Endpoint { get; }
    public bool IsRunning => Volatile.Read(ref disposed) == 0 && Volatile.Read(ref available) == 1;
    public bool HasListenerFault => Volatile.Read(ref listenerFault) != 0;
    // Diagnostic only: concurrent requests can update this observation. It
    // does not authorize browsing or identify a particular request.
    public Failure LastFailure => (Failure)Volatile.Read(ref lastFailure);
    public string? LastUpstreamError => Volatile.Read(ref lastUpstreamError);
    public event Action? UpstreamErrorStateChanged;

    private void SetLastUpstreamError(string? value)
    {
        var previous = Interlocked.Exchange(ref lastUpstreamError, value);
        if (!string.Equals(previous, value, StringComparison.Ordinal))
        {
            try { UpstreamErrorStateChanged?.Invoke(); }
            catch { }
        }
    }

    public GatewayRoutingMode CurrentMode
    {
        get
        {
            lock (routeGate)
                return currentRoute?.Mode ?? GatewayRoutingMode.Upstream;
        }
    }

    public ProxyProtocol CurrentProtocol
    {
        get
        {
            lock (routeGate)
                return currentRoute?.Protocol ?? protocol;
        }
    }

    public IPEndPoint? CurrentUpstream
    {
        get
        {
            lock (routeGate)
                return currentRoute is null ? upstream : currentRoute.Upstream;
        }
    }

    /// <summary>
    /// Starts a per-profile loopback gateway supporting real-time thread-safe hot-swapping
    /// between direct pass-through, HTTP/HTTPS/SOCKS5h upstreams, and fail-closed blocking.
    /// Starts fail-closed until a route is explicitly applied.
    /// </summary>
    public static LoopbackProxyGateway StartStandardProfile(IPAddress? listenAddress = null)
    {
        listenAddress ??= IPAddress.Loopback;
        if (!listenAddress.Equals(IPAddress.Loopback) && !listenAddress.Equals(IPAddress.IPv6Loopback))
            throw new ArgumentException("The gateway listener must use an exact loopback address.", nameof(listenAddress));
        listenAddress = new IPAddress(listenAddress.GetAddressBytes());
        return new LoopbackProxyGateway(new IPEndPoint(listenAddress, 0), ProxyProtocol.Direct, [], 128,
            TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5), null, null, listenAddress,
            developerMode: true, developerTlsHost: null, standardProfileDynamic: true);
    }

    public void SwitchToDirect()
    {
        EnsureHotSwappable();
        SwapRoute(GatewayRoute.CreateDirect(stopping.Token));
    }

    public void FailClose()
    {
        EnsureHotSwappable();
        SwapRoute(GatewayRoute.CreateFailClosed(stopping.Token));
    }

    public void SwitchToUpstream(ProxyProtocol upstreamProtocol, IPEndPoint upstreamEndpoint,
        Socks5FixtureCredentials? credentials = null, string? tlsTargetHost = null)
    {
        EnsureHotSwappable();
        ArgumentNullException.ThrowIfNull(upstreamEndpoint);
        if (upstreamProtocol is not (ProxyProtocol.Http or ProxyProtocol.Https or ProxyProtocol.Socks5))
            throw new ArgumentException("Upstream protocol must be HTTP, HTTPS, or SOCKS5h.", nameof(upstreamProtocol));
        if (upstreamEndpoint.Port is < 1 or > 65535 || upstreamEndpoint.Equals(Endpoint))
            throw new ArgumentException("Upstream endpoint must use a valid port and cannot target this loopback gateway.", nameof(upstreamEndpoint));
        var copied = credentials?.Copy();
        try
        {
            ValidateRawCredentials(upstreamProtocol, copied);
            var effectiveTlsHost = upstreamProtocol == ProxyProtocol.Https
                ? (string.IsNullOrWhiteSpace(tlsTargetHost) ? upstreamEndpoint.Address.ToString() : tlsTargetHost)
                : null;
            SwapRoute(GatewayRoute.CreateUpstream(stopping.Token, upstreamProtocol,
                new IPEndPoint(new IPAddress(upstreamEndpoint.Address.GetAddressBytes()), upstreamEndpoint.Port),
                copied, effectiveTlsHost));
        }
        catch
        {
            if (copied is { } c) { CryptographicOperations.ZeroMemory(c.Username); CryptographicOperations.ZeroMemory(c.Password); }
            throw;
        }
    }

    /// <summary>
    /// Applies a profile's saved proxy configuration (or Direct pass-through) in real time.
    /// If a configured proxy fails validation, DPAPI credential reading, or DNS resolution,
    /// the gateway immediately enters fail-closed mode (502 Bad Gateway, no direct fallback).
    /// </summary>
    public async Task<ProfileProxyStatus> ApplyProfileProxyAsync(
        ProxyConfiguration? configuration,
        Guid profileId,
        IProxyCredentialVault? vault,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        CancellationToken cancellation = default)
    {
        EnsureHotSwappable();
        if (profileId == Guid.Empty) throw new ArgumentException("A profile identifier is required.", nameof(profileId));

        if (configuration is null || configuration.Settings.Protocol == ProxyProtocol.Direct)
        {
            SwitchToDirect();
            return ProfileProxyStatus.BrowserDefaults();
        }

        var draft = configuration.Settings;
        (byte[] Username, byte[] Password)? rawCredentials = null;
        try
        {
            if (configuration.ProfileId != profileId)
                throw new ArgumentException("The proxy configuration belongs to a different profile.");
            ProxyValidation.Validate(draft);
            if (draft.Protocol is not (ProxyProtocol.Http or ProxyProtocol.Https or ProxyProtocol.Socks5))
                throw new ArgumentException("Unsupported proxy protocol.");

            if (draft.AuthenticationRequired)
            {
                if (vault is null || draft.CredentialId is not Guid credId || credId == Guid.Empty)
                    throw new IOException("Saved proxy credentials are missing.");
                var stored = vault.Read(profileId, credId);
                ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, stored);
                var userBytes = StrictUtf8.GetBytes(stored.Username);
                var passBytes = StrictUtf8.GetBytes(stored.Password);
                rawCredentials = (userBytes, passBytes);
                ValidateRawCredentials(draft.Protocol, rawCredentials);
            }

            IPEndPoint resolvedEndpoint;
            if (IPAddress.TryParse(draft.Host, out var literalAddress))
            {
                resolvedEndpoint = new IPEndPoint(literalAddress, draft.Port);
            }
            else
            {
                using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                dnsCts.CancelAfter(TimeSpan.FromSeconds(8));
                var resolver = dnsResolver ?? ((host, token) => Dns.GetHostAddressesAsync(host, token));
                var addresses = await resolver(draft.Host, dnsCts.Token).ConfigureAwait(false);
                var chosen = addresses?.FirstOrDefault(a =>
                                 a.AddressFamily == AddressFamily.InterNetwork && !new IPEndPoint(a, draft.Port).Equals(Endpoint))
                             ?? addresses?.FirstOrDefault(a =>
                                 a.AddressFamily == AddressFamily.InterNetworkV6 && !new IPEndPoint(a, draft.Port).Equals(Endpoint));
                if (chosen is null)
                    throw new IOException($"DNS resolution returned no usable address for proxy host '{draft.Host}'.");
                resolvedEndpoint = new IPEndPoint(new IPAddress(chosen.GetAddressBytes()), draft.Port);
            }

            if (resolvedEndpoint.Equals(Endpoint))
                throw new ArgumentException("Proxy endpoint cannot point to this profile's local loopback gateway.");

            var tlsTarget = draft.Protocol == ProxyProtocol.Https ? draft.Host : null;
            var nextRoute = GatewayRoute.CreateUpstream(stopping.Token, draft.Protocol, resolvedEndpoint, rawCredentials, tlsTarget);
            rawCredentials = null; // Ownership transferred to nextRoute.
            SwapRoute(nextRoute);
            return ProfileProxyStatus.ActiveUpstream(draft.Protocol, draft.Host, draft.Port);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or SocketException or OperationCanceledException or UnauthorizedAccessException)
        {
            if (rawCredentials is { } c)
            {
                CryptographicOperations.ZeroMemory(c.Username);
                CryptographicOperations.ZeroMemory(c.Password);
            }
            FailClose();
            var reason = ex switch
            {
                SocketException => $"DNS resolution failed for proxy host '{draft.Host}'.",
                OperationCanceledException when !cancellation.IsCancellationRequested => $"DNS resolution timed out for proxy host '{draft.Host}'.",
                OperationCanceledException => "Proxy activation was canceled.",
                UnauthorizedAccessException => "Saved proxy credentials are inaccessible.",
                _ => ex.Message
            };
            return ProfileProxyStatus.FailClosedError(draft.Protocol, reason);
        }
    }

    private void EnsureHotSwappable()
    {
        if (!allowRouteHotSwap)
            throw new InvalidOperationException("This gateway instance has a fixed proxy route and cannot be hot-swapped.");
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
    }

    private void SwapRoute(GatewayRoute nextRoute)
    {
        GatewayRoute? previous;
        string? previousError;
        var nextError = nextRoute.Mode == GatewayRoutingMode.FailClosed ? "502 Bad Gateway (proxy fail-closed)" : null;
        lock (routeGate)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                nextRoute.RetireAndRelease();
                throw new ObjectDisposedException(nameof(LoopbackProxyGateway));
            }
            previous = currentRoute;
            currentRoute = nextRoute;
            previousError = Interlocked.Exchange(ref lastUpstreamError, nextError);
        }
        previous?.RetireAndRelease();
        if (!string.Equals(previousError, nextError, StringComparison.Ordinal))
        {
            try { UpstreamErrorStateChanged?.Invoke(); }
            catch { }
        }
    }

    private GatewayRoute AcquireCurrentRoute()
    {
        lock (routeGate)
        {
            var route = currentRoute ?? throw new InvalidOperationException("Dynamic route is not initialized.");
            route.AddRef();
            return route;
        }
    }

    private static void ValidateRawCredentials(ProxyProtocol upstreamProtocol, (byte[] Username, byte[] Password)? credentials)
    {
        if (credentials is not { } c) return;
        if (upstreamProtocol == ProxyProtocol.Socks5)
        {
            if (c.Username.Length is < 1 or > 255 || c.Password.Length is < 1 or > 255 ||
                c.Username.Any(b => b < 32 || b == 127) || c.Password.Any(b => b < 32 || b == 127))
                throw new ArgumentException("SOCKS5h credentials must each contain 1 to 255 printable bytes.");
        }
        else if (upstreamProtocol is ProxyProtocol.Http or ProxyProtocol.Https)
        {
            if (c.Username.Length < 1 || c.Password.Length < 1 ||
                c.Username.Any(b => b < 32 || b == 127 || b == (byte)':') ||
                c.Password.Any(b => b < 32 || b == 127))
                throw new ArgumentException("HTTP Basic credentials contain unsupported characters.");
        }
    }

    /// <summary>Opt-in application proxy. This is not an OS network boundary.</summary>
    public static LoopbackProxyGateway StartDeveloper(Uri proxy, Socks5FixtureCredentials? credentials = null)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        var value = proxy.OriginalString;
        if (!proxy.IsAbsoluteUri || proxy.Scheme is not ("http" or "https" or "socks5" or "socks5h") || string.IsNullOrEmpty(proxy.Host) ||
            proxy.UserInfo.Length != 0 || proxy.Port is < 1 or > 65535 || proxy.AbsolutePath != "/" ||
            proxy.Query.Length != 0 || proxy.Fragment.Length != 0 || value.Any(char.IsWhiteSpace) ||
            value.LastIndexOf(':') <= value.IndexOf("://", StringComparison.Ordinal) + 2 ||
            !int.TryParse(value.AsSpan(value.LastIndexOf(':') + 1), out var explicitPort) || explicitPort != proxy.Port)
            throw new ArgumentException("Developer proxy must be an HTTP, HTTPS, SOCKS5 or SOCKS5h URL with an explicit port and no embedded credentials.", nameof(proxy));
        var validated = proxy;
        // Resolving the upstream's hostname here would itself issue local DNS
        // traffic, before the browser's resolver restrictions take effect.
        if (!IPAddress.TryParse(validated.Host.Trim('[', ']'), out var address))
            throw new ArgumentException("Developer proxy host must be a literal IP address.", nameof(proxy));
        var copied = credentials?.Copy();
        try
        {
            if (copied is { } c && (c.Username.Any(b => b < 32 || b == 127 || b == (byte)':') ||
                c.Password.Any(b => b < 32 || b == 127)))
                throw new ArgumentException("Invalid developer proxy credentials.");
            return new LoopbackProxyGateway(new IPEndPoint(address, validated.Port),
                validated.Scheme switch
                {
                    "socks5" or "socks5h" => ProxyProtocol.Socks5,
                    "https" => ProxyProtocol.Https,
                    _ => ProxyProtocol.Http
                }, [], 128,
                TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5), copied, null, IPAddress.Loopback, developerMode: true,
                developerTlsHost: validated.Scheme == "https" ? validated.DnsSafeHost : null);
        }
        catch
        {
            if (copied is { } c) { CryptographicOperations.ZeroMemory(c.Username); CryptographicOperations.ZeroMemory(c.Password); }
            throw;
        }
    }

    public static LoopbackProxyGateway StartBound(ProxyConfiguration configuration, IEnumerable<IPEndPoint> approvedDestinations,
        ProxyBoundCredentials? credentials = null, int connectionLimit = 16, TimeSpan? connectTimeout = null, TimeSpan? idleTimeout = null,
        int? controlledHostnamePort = null, IPAddress? listenAddress = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.ProfileId == Guid.Empty || configuration.Id == Guid.Empty || configuration.Revision < 1)
            throw new ArgumentException("A saved profile proxy configuration is required.", nameof(configuration));
        if (credentials is not null && !credentials.Matches(configuration))
            throw new ArgumentException("Credentials do not match this proxy configuration revision.", nameof(credentials));
        return Start(configuration.Settings, approvedDestinations, connectionLimit, connectTimeout, credentials?.Material, idleTimeout, controlledHostnamePort, listenAddress);
    }

    public static LoopbackProxyGateway Start(ProxyDraft upstream, IEnumerable<IPEndPoint> approvedDestinations,
        int connectionLimit = 16, TimeSpan? connectTimeout = null, Socks5FixtureCredentials? credentials = null, TimeSpan? idleTimeout = null,
        int? controlledHostnamePort = null, IPAddress? listenAddress = null)
    {
        listenAddress ??= IPAddress.Loopback;
        if (!listenAddress.Equals(IPAddress.Loopback) && !listenAddress.Equals(IPAddress.IPv6Loopback))
            throw new ArgumentException("The gateway listener must use an exact loopback address.", nameof(listenAddress));
        listenAddress = new IPAddress(listenAddress.GetAddressBytes());
        ProxyValidation.Validate(upstream);
        if (upstream.Protocol is not (ProxyProtocol.Http or ProxyProtocol.Https or ProxyProtocol.Socks5) ||
            !IPAddress.TryParse(upstream.Host, out var upstreamAddress) || !IPAddress.IsLoopback(upstreamAddress))
            throw new NotSupportedException("This experimental gateway only supports HTTP, HTTPS and SOCKS5 upstreams at literal loopback addresses.");
        if (upstream.AuthenticationRequired != (credentials is not null))
            throw new ArgumentException("The upstream credential reference and supplied credentials must agree.");
        if (connectionLimit is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(connectionLimit));
        var timeout = connectTimeout ?? TimeSpan.FromSeconds(10);
        if (timeout < TimeSpan.FromMilliseconds(100) || timeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(connectTimeout));
        var idle = idleTimeout ?? TimeSpan.FromSeconds(30);
        if (idle < TimeSpan.FromSeconds(1) || idle > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(idleTimeout));
        ArgumentNullException.ThrowIfNull(approvedDestinations);
        var approved = new HashSet<IPEndPoint>();
        foreach (var item in approvedDestinations)
        {
            if (item is null || !IPAddress.IsLoopback(item.Address) || item.Port is < 1 or > 65535)
                throw new ArgumentException("Only explicit loopback destinations are permitted.", nameof(approvedDestinations));
            approved.Add(new IPEndPoint(item.Address, item.Port));
            if (approved.Count > 128) throw new ArgumentException("Too many approved destinations.", nameof(approvedDestinations));
        }
        if (approved.Count == 0) throw new ArgumentException("An approved destination is required.", nameof(approvedDestinations));
        if (controlledHostnamePort is int hostPort && !approved.Any(e => e.Port == hostPort))
            throw new ArgumentException("The controlled hostname port must match an approved loopback fixture.", nameof(controlledHostnamePort));
        var copied = credentials?.Copy();
        try
        {
            if (upstream.Protocol is ProxyProtocol.Http or ProxyProtocol.Https && copied is { } c &&
                (c.Username.Any(b => b is < 32 or 127 or (byte)':') || c.Password.Any(b => b is < 32 or 127)))
                throw new ArgumentException("HTTP Basic credentials contain unsupported characters.");
            return new LoopbackProxyGateway(new IPEndPoint(upstreamAddress, upstream.Port), upstream.Protocol, approved, connectionLimit, timeout, idle, copied, controlledHostnamePort, listenAddress);
        }
        catch
        {
            if (copied is { } c) { CryptographicOperations.ZeroMemory(c.Username); CryptographicOperations.ZeroMemory(c.Password); }
            throw;
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stopping.Token).ConfigureAwait(false);
                if (!slots.Wait(0)) { client.Dispose(); continue; }
                var id = Interlocked.Increment(ref nextConnection);
                var task = HandleAsync(client);
                connections[id] = task;
                _ = task.ContinueWith(_ => { connections.TryRemove(id, out var ignored); slots.Release(); },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (!stopping.IsCancellationRequested) Volatile.Write(ref listenerFault, 1);
        }
        finally
        {
            Volatile.Write(ref available, 0);
            // A failed listener revokes its routing lifetime and stops existing work.
            stopping.Cancel();
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        if (developerMode) { await HandleDeveloperAsync(client).ConfigureAwait(false); return; }
        using (client)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token))
        {
            var stream = client.GetStream();
            var responseStarted = false;
            try
            {
                deadline.CancelAfter(handshakeTimeout);
                var header = await ReadHeaderAsync(stream, deadline.Token).ConfigureAwait(false);
                var request = ParseRequest(header);
                if (request.Hostname is null ? request.Destination is null || !destinations.Contains(request.Destination)
                    : controlledHostnamePort != request.Port)
                    throw new InvalidDataException("Destination not approved.");
                using var remote = new TcpClient(upstream.AddressFamily);
                await remote.ConnectAsync(upstream.Address, upstream.Port, deadline.Token).ConfigureAwait(false);
                using var tls = protocol == ProxyProtocol.Https ? new SslStream(remote.GetStream(), leaveInnerStreamOpen: false) : null;
                Stream upstreamStream = tls is null ? remote.GetStream() : tls;
                if (tls is not null)
                {
                    // The upstream's literal address is its TLS identity. System
                    // certificate and hostname validation remain fully enabled.
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = upstream.Address.ToString()
                    }, deadline.Token).ConfigureAwait(false);
                }
                if (protocol == ProxyProtocol.Socks5)
                    await ConnectSocksAsync(upstreamStream, request, deadline.Token).ConfigureAwait(false);
                if (protocol is ProxyProtocol.Http or ProxyProtocol.Https)
                {
                    var upstreamRequest = BuildUpstreamRequest(request.UpstreamRequest);
                    try { await upstreamStream.WriteAsync(upstreamRequest, deadline.Token).ConfigureAwait(false); }
                    finally { CryptographicOperations.ZeroMemory(upstreamRequest); }
                }
                else if (!request.IsConnect)
                    await upstreamStream.WriteAsync(Encoding.ASCII.GetBytes(request.OriginRequest), deadline.Token).ConfigureAwait(false);
                if (request.IsConnect)
                {
                    if (protocol is ProxyProtocol.Http or ProxyProtocol.Https)
                    {
                        var upstreamHeader = await ReadHeaderAsync(upstreamStream, deadline.Token).ConfigureAwait(false);
                        var status = ParseConnectStatus(upstreamHeader);
                        if (status == 407) throw new Http407ObservedException();
                        if (status is < 200 or >= 300) throw new IOException("Upstream rejected the tunnel.");
                    }
                    responseStarted = true;
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), deadline.Token).ConfigureAwait(false);
                    deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                    using var tunnel = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    tunnel.CancelAfter(idleTimeout);
                    var outbound = CopyWithIdleDeadlineAsync(stream, upstreamStream, tunnel);
                    var inbound = CopyWithIdleDeadlineAsync(upstreamStream, stream, tunnel);
                    await Task.WhenAny(outbound, inbound).ConfigureAwait(false);
                    if (tunnel.IsCancellationRequested && !stopping.IsCancellationRequested)
                        Volatile.Write(ref lastFailure, (int)Failure.Timeout);
                    tunnel.Cancel();
                    try { await Task.WhenAll(outbound, inbound).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (tunnel.IsCancellationRequested) { }
                }
                else
                {
                    // Bound the wait for the first response and reject ambiguous framing.
                    var upstreamHeader = await ReadHeaderAsync(upstreamStream, deadline.Token).ConfigureAwait(false);
                    if (ValidateForwardResponse(upstreamHeader) == 407) throw new Http407ObservedException();
                    responseStarted = true;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(upstreamHeader), deadline.Token).ConfigureAwait(false);
                    deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                    using var responseDeadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    responseDeadline.CancelAfter(idleTimeout);
                    await CopyWithIdleDeadlineAsync(upstreamStream, stream, responseDeadline).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or OperationCanceledException or ObjectDisposedException or AuthenticationException)
            {
                var failure = ex is Http407ObservedException ? Failure.Http407Observed :
                    ex is ProxyAuthenticationRejectedException ? Failure.AuthenticationRejected :
                    ex is OperationCanceledException && !stopping.IsCancellationRequested ? Failure.Timeout :
                    ex is InvalidDataException ? Failure.InvalidMessage : Failure.TransportError;
                Volatile.Write(ref lastFailure, (int)failure);
                if (!responseStarted && !stopping.IsCancellationRequested)
                {
                    try { await stream.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), stopping.Token).ConfigureAwait(false); }
                    catch (Exception writeError) when (writeError is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                }
            }
        }
    }

    private async Task HandleDeveloperAsync(TcpClient client)
    {
        var route = AcquireCurrentRoute();
        try
        {
            using (client)
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(route.CancellationToken))
            {
                var stream = client.GetStream();
                var responseStarted = false;
                (byte[] Username, byte[] Password)? routeCredentials = null;
                try
                {
                    deadline.CancelAfter(handshakeTimeout);
                    var header = await ReadDeveloperHeaderAsync(stream, deadline.Token).ConfigureAwait(false);
                    if (route.Mode == GatewayRoutingMode.FailClosed)
                        throw new IOException("Proxy route is fail-closed.");

                    var lines = header.Split("\r\n", StringSplitOptions.None);
                    var first = lines[0].Split(' ');
                    var connect = first.Length == 3 && first[0] == "CONNECT";
                    if (first.Length != 3 || first[2] != "HTTP/1.1" ||
                        first[0].Length == 0 || first[0].Any(c => !char.IsAsciiLetter(c)) ||
                        first[1].Any(c => c <= ' ' || c > '~' || c == '\\') ||
                        !Uri.TryCreate(connect ? "http://" + first[1] : first[1], UriKind.Absolute, out var target) ||
                        target.Scheme != "http" || target.UserInfo.Length != 0 || target.Fragment.Length != 0 ||
                        target.Port is < 1 or > 65535 || (connect && (!HasExplicitPort(first[1]) || target.AbsolutePath != "/" || target.Query.Length != 0)))
                        throw new InvalidDataException("Invalid developer proxy request.");
                    if (lines.Length > MaxHeaderCount + 3) throw new InvalidDataException("Too many request headers.");

                    var targetHost = target.IdnHost.Trim('[', ']');
                    var targetIsIp = IPAddress.TryParse(targetHost, out var targetIp);
                    if (targetIsIp && new IPEndPoint(targetIp!, target.Port).Equals(Endpoint))
                        throw new InvalidDataException("Proxy self-loop rejected.");

                    long? contentLength = null;
                    var chunked = false;
                    var upgrade = false;
                    string? requestOrigin = null;
                    string? requestReferer = null;
                    foreach (var line in lines.Skip(1).Take(lines.Length - 3))
                    {
                        var colon = line.IndexOf(':');
                        if (colon <= 0 || line[0] is ' ' or '\t' || line[..colon].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                            throw new InvalidDataException("Invalid developer proxy header.");
                        var name = line[..colon];
                        var field = line[(colon + 1)..].Trim();
                        if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        {
                            if (contentLength is not null || field.Length == 0 || field.Any(c => !char.IsAsciiDigit(c)) ||
                                !long.TryParse(field, out var length) || length < 0)
                                throw new InvalidDataException("Invalid request framing.");
                            contentLength = length;
                        }
                        if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                        {
                            if (chunked || !field.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("Invalid request framing.");
                            chunked = true;
                        }
                        if (name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase)) upgrade = true;
                        if (name.Equals("Origin", StringComparison.OrdinalIgnoreCase)) requestOrigin ??= field;
                        else if (name.Equals("Referer", StringComparison.OrdinalIgnoreCase)) requestReferer ??= field;
                    }
                    if ((chunked && contentLength is not null) || (connect && (chunked || contentLength.GetValueOrDefault() != 0)))
                        throw new InvalidDataException("Invalid request framing.");
                    if (WebView2ParityPolicy.IsPrivateOrLoopbackHost(targetHost) &&
                        (WebView2ParityPolicy.IsPublicWebOrigin(requestOrigin) || WebView2ParityPolicy.IsPublicWebOrigin(requestReferer)))
                    {
                        responseStarted = true;
                        await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), deadline.Token).ConfigureAwait(false);
                        return;
                    }
                    // Strip hop-by-hop and proxy-revealing headers (Proxy-Authorization, Proxy-Connection,
                    // X-Forwarded-For, Via, Forwarded, X-Real-IP) while preserving exact Chromium/Edge header ordering.
                    header = SanitizeOutboundHeaderBlock(header, connect, upgrade);
                    lines = header.Split("\r\n", StringSplitOptions.None);

                    TcpClient? remote = null;
                    SslStream? tls = null;
                    try
                    {
                        Stream upstreamStream;
                        var routeProtocol = route.Protocol;
                        if (route.Mode == GatewayRoutingMode.Direct)
                        {
                            remote = targetIsIp ? new TcpClient(targetIp!.AddressFamily) : new TcpClient();
                            if (targetIsIp)
                                await remote.ConnectAsync(targetIp!, target.Port, deadline.Token).ConfigureAwait(false);
                            else
                                await remote.ConnectAsync(targetHost, target.Port, deadline.Token).ConfigureAwait(false);
                            if (remote.Client.RemoteEndPoint is IPEndPoint remoteEp && remoteEp.Equals(Endpoint))
                                throw new InvalidDataException("Proxy self-loop rejected.");
                            upstreamStream = remote.GetStream();
                            if (connect)
                            {
                                responseStarted = true;
                                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), deadline.Token).ConfigureAwait(false);
                            }
                            else
                            {
                                var originHeader = first[0] + " " + target.PathAndQuery + " HTTP/1.1\r\n" +
                                    string.Join("\r\n", lines.Skip(1).Take(lines.Length - 3)) + "\r\n\r\n";
                                await upstreamStream.WriteAsync(Encoding.Latin1.GetBytes(originHeader), deadline.Token).ConfigureAwait(false);
                            }
                        }
                        else
                        {
                            var routeUpstream = route.Upstream ?? throw new IOException("Upstream endpoint unavailable.");
                            routeCredentials = route.CopyCredentialsOrNull();
                            remote = new TcpClient(routeUpstream.AddressFamily);
                            await remote.ConnectAsync(routeUpstream.Address, routeUpstream.Port, deadline.Token).ConfigureAwait(false);
                            tls = route.TlsTargetHost is null ? null : new SslStream(remote.GetStream(), leaveInnerStreamOpen: false);
                            upstreamStream = tls is null ? remote.GetStream() : tls;
                            if (tls is not null)
                                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = route.TlsTargetHost }, deadline.Token).ConfigureAwait(false);

                            if (routeProtocol == ProxyProtocol.Socks5)
                            {
                                if (!targetIsIp && (targetHost.Length is < 1 or > 255 || targetHost.Any(c => c > 127)))
                                    throw new InvalidDataException("Invalid SOCKS5 destination.");
                                var request = new Request(targetIsIp ? new IPEndPoint(targetIp!, target.Port) : null, targetIsIp ? null : targetHost,
                                    target.Port, connect, "", "");
                                await ConnectSocksAsync(upstreamStream, request, routeCredentials, deadline.Token).ConfigureAwait(false);
                                SetLastUpstreamError(null);
                                if (connect)
                                {
                                    responseStarted = true;
                                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), deadline.Token).ConfigureAwait(false);
                                }
                                else
                                {
                                    var originHeader = first[0] + " " + target.PathAndQuery + " HTTP/1.1\r\n" +
                                        string.Join("\r\n", lines.Skip(1).Take(lines.Length - 3)) + "\r\n\r\n";
                                    await upstreamStream.WriteAsync(Encoding.Latin1.GetBytes(originHeader), deadline.Token).ConfigureAwait(false);
                                }
                            }
                            else
                            {
                                var upstreamRequest = BuildUpstreamRequest(header, routeCredentials);
                                try { await upstreamStream.WriteAsync(upstreamRequest, deadline.Token).ConfigureAwait(false); }
                                finally { CryptographicOperations.ZeroMemory(upstreamRequest); }
                            }
                        }

                        using var relay = CancellationTokenSource.CreateLinkedTokenSource(route.CancellationToken);
                        relay.CancelAfter(idleTimeout);
                        Task? outbound = null;
                        var tunnel = (route.Mode == GatewayRoutingMode.Direct || routeProtocol == ProxyProtocol.Socks5) && connect;
                        if (!connect)
                            outbound = CopyDeveloperBodyAsync(stream, upstreamStream, contentLength.GetValueOrDefault(), chunked, relay.Token);
                        if (!tunnel)
                        {
                            for (var informational = 0; ; informational++)
                            {
                                if (informational > 16) throw new InvalidDataException("Too many informational responses.");
                                var response = await ReadDeveloperHeaderAsync(upstreamStream, deadline.Token).ConfigureAwait(false);
                                var responseParts = response.Split("\r\n", 2)[0].Split(' ', 3);
                                if (responseParts.Length < 2 || responseParts[0] is not ("HTTP/1.0" or "HTTP/1.1") ||
                                    responseParts[1].Length != 3 || responseParts[1].Any(c => !char.IsAsciiDigit(c)) ||
                                    !int.TryParse(responseParts[1], out var status) || status is < 100 or > 599)
                                    throw new InvalidDataException("Invalid upstream response.");
                                // Authentication challenges belong to the upstream hop. Do
                                // not forward them to the browser (or expose their contents).
                                if (route.Mode == GatewayRoutingMode.Upstream && routeProtocol != ProxyProtocol.Socks5 && status == 407)
                                {
                                    SetLastUpstreamError("HTTP 407 Proxy Authentication Required (invalid-credentials)");
                                    throw new Http407ObservedException();
                                }
                                var interim = status is >= 100 and < 200 && status != 101;
                                if (!interim)
                                {
                                    responseStarted = true;
                                    if (route.Mode == GatewayRoutingMode.Upstream)
                                    {
                                        if ((connect && status >= 400) || (!connect && status is 502 or 503 or 504))
                                            SetLastUpstreamError(FormatUpstreamHttpStatus(status, responseParts));
                                        else if (connect ? (status is >= 200 and < 300) : (status is >= 200 and < 500 && status != 407))
                                            SetLastUpstreamError(null);
                                    }
                                }
                                await stream.WriteAsync(Encoding.Latin1.GetBytes(response), deadline.Token).ConfigureAwait(false);
                                if (interim) continue;
                                tunnel = (connect && status is >= 200 and < 300) || (!connect && upgrade && status == 101);
                                break;
                            }
                        }
                        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                        if (tunnel)
                        {
                            if (outbound is not null) await outbound.ConfigureAwait(false);
                            outbound = CopyWithIdleDeadlineAsync(stream, upstreamStream, relay);
                        }
                        var inbound = CopyWithIdleDeadlineAsync(upstreamStream, stream, relay);
                        if (tunnel) await Task.WhenAny(outbound!, inbound).ConfigureAwait(false);
                        else await inbound.ConfigureAwait(false);
                        relay.Cancel();
                        try { await Task.WhenAll(outbound ?? Task.CompletedTask, inbound).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (relay.IsCancellationRequested) { }
                    }
                    finally
                    {
                        tls?.Dispose();
                        remote?.Dispose();
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or OperationCanceledException or ObjectDisposedException or AuthenticationException)
                {
                    var failure = ex is Http407ObservedException ? Failure.Http407Observed :
                        ex is ProxyAuthenticationRejectedException ? Failure.AuthenticationRejected :
                        ex is OperationCanceledException && !stopping.IsCancellationRequested && !route.IsRetired ? Failure.Timeout :
                        ex is InvalidDataException ? Failure.InvalidMessage : Failure.TransportError;
                    Volatile.Write(ref lastFailure, (int)failure);
                    if (!stopping.IsCancellationRequested && !route.IsRetired)
                    {
                        if (ex is Http407ObservedException)
                            SetLastUpstreamError("HTTP 407 Proxy Authentication Required (invalid-credentials)");
                        else if (ex is ProxyAuthenticationRejectedException authEx)
                            SetLastUpstreamError(authEx.Detail);
                        else if (ex is UpstreamProxyStatusException upstreamEx)
                            SetLastUpstreamError(upstreamEx.Detail);
                        else if (route.Mode == GatewayRoutingMode.FailClosed)
                            SetLastUpstreamError("502 Bad Gateway (proxy fail-closed)");
                        else if (route.Mode == GatewayRoutingMode.Upstream)
                        {
                            var detail = ex switch
                            {
                                AuthenticationException => "HTTPS proxy TLS handshake failed — 502 Bad Gateway",
                                OperationCanceledException => "Upstream proxy timed out — 504 Gateway Timeout",
                                SocketException sockEx => $"Upstream proxy unreachable ({sockEx.SocketErrorCode}) — 502 Bad Gateway",
                                _ => "502 Bad Gateway (upstream proxy error)"
                            };
                            SetLastUpstreamError(detail);
                        }
                    }
                    if (!responseStarted && !stopping.IsCancellationRequested)
                    {
                        try { await stream.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), stopping.Token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                    }
                }
                finally
                {
                    if (routeCredentials is { } c)
                    {
                        CryptographicOperations.ZeroMemory(c.Username);
                        CryptographicOperations.ZeroMemory(c.Password);
                    }
                }
            }
        }
        finally
        {
            route.Release();
        }
    }

    // Forward exactly one framed request body. Subsequent proxy requests must
    // open a new connection and pass through authentication and routing again.
    private static async Task CopyDeveloperBodyAsync(Stream source, Stream destination, long length, bool chunked, CancellationToken token)
    {
        var buffer = new byte[8192];
        async Task CopyBytes(long count)
        {
            while (count > 0)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(count, buffer.Length)), token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                count -= read;
            }
        }
        async Task<string> ReadLine()
        {
            var line = new List<byte>();
            var single = new byte[1];
            while (line.Count < MaxHeaderBytes)
            {
                await source.ReadExactlyAsync(single, token).ConfigureAwait(false);
                line.Add(single[0]);
                if (single[0] == 10)
                {
                    if (line.Count < 2 || line[^2] != 13) throw new InvalidDataException("Invalid chunk framing.");
                    var bytes = line.ToArray();
                    return Encoding.Latin1.GetString(bytes, 0, bytes.Length - 2);
                }
                if ((single[0] < 32 && single[0] is not (9 or 13)) || single[0] == 127 ||
                    (line.Count > 1 && line[^2] == 13)) throw new InvalidDataException("Invalid chunk framing.");
            }
            throw new InvalidDataException("Chunk line too large.");
        }
        try
        {
            if (!chunked) { await CopyBytes(length).ConfigureAwait(false); return; }
            while (true)
            {
                var line = await ReadLine().ConfigureAwait(false);
                var sizeText = line.Split(';', 2)[0];
                if (sizeText.Length == 0 || !long.TryParse(sizeText, System.Globalization.NumberStyles.AllowHexSpecifier,
                        System.Globalization.CultureInfo.InvariantCulture, out var size) || size < 0)
                    throw new InvalidDataException("Invalid chunk size.");
                await destination.WriteAsync(Encoding.Latin1.GetBytes(line + "\r\n"), token).ConfigureAwait(false);
                if (size == 0)
                {
                    var trailers = 0;
                    var trailerBytes = 0;
                    while (true)
                    {
                        var trailer = await ReadLine().ConfigureAwait(false);
                        trailerBytes += trailer.Length + 2;
                        if (trailerBytes > MaxHeaderBytes) throw new InvalidDataException("Trailers too large.");
                        if (trailer.Length == 0)
                        {
                            await destination.WriteAsync("\r\n"u8.ToArray(), token).ConfigureAwait(false);
                            break;
                        }
                        var colon = trailer.IndexOf(':');
                        if (++trailers > MaxHeaderCount || colon <= 0 ||
                            trailer[..colon].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                            throw new InvalidDataException("Invalid trailer.");
                        var name = trailer[..colon];
                        if (!IsStrippedProxyRevealHeader(name))
                            await destination.WriteAsync(Encoding.Latin1.GetBytes(trailer + "\r\n"), token).ConfigureAwait(false);
                    }
                    return;
                }
                await CopyBytes(size).ConfigureAwait(false);
                var ending = new byte[2];
                await source.ReadExactlyAsync(ending, token).ConfigureAwait(false);
                if (ending[0] != 13 || ending[1] != 10) throw new InvalidDataException("Invalid chunk ending.");
                await destination.WriteAsync(ending, token).ConfigureAwait(false);
            }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    private static async Task<string> ReadDeveloperHeaderAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[MaxHeaderBytes];
        for (var count = 0; count < buffer.Length; count++)
        {
            if (await stream.ReadAsync(buffer.AsMemory(count, 1), token).ConfigureAwait(false) != 1) throw new EndOfStreamException();
            var value = buffer[count];
            if ((value < 32 && value is not (9 or 10 or 13)) || value == 127 ||
                (count > 0 && buffer[count - 1] == 13 && value != 10) ||
                (value == 10 && (count == 0 || buffer[count - 1] != 13)))
                throw new InvalidDataException("Invalid HTTP header.");
            if (count >= 3 && buffer[count - 3] == 13 && buffer[count - 2] == 10 && buffer[count - 1] == 13 && value == 10)
                return Encoding.Latin1.GetString(buffer, 0, count + 1);
        }
        throw new InvalidDataException("HTTP header too large.");
    }

    private sealed class ProxyAuthenticationRejectedException(string detail = "SOCKS5h authentication rejected (invalid-credentials)") : IOException
    {
        public string Detail { get; } = detail;
    }

    private sealed class UpstreamProxyStatusException(string detail) : IOException
    {
        public string Detail { get; } = detail;
    }

    private sealed class Http407ObservedException : IOException;

    private static string FormatUpstreamHttpStatus(int status, string[] responseParts)
    {
        if (responseParts.Length >= 3 && !string.IsNullOrWhiteSpace(responseParts[2]))
        {
            var sanitized = new string(responseParts[2].Trim()
                .Where(c => c is >= ' ' and <= '~')
                .Take(48)
                .ToArray())
                .Trim();
            if (sanitized.Length > 0)
                return $"HTTP {status} {sanitized}";
        }
        return status switch
        {
            502 => "HTTP 502 Bad Gateway",
            503 => "HTTP 503 Service Unavailable",
            504 => "HTTP 504 Gateway Timeout",
            403 => "HTTP 403 Forbidden",
            _ => $"HTTP {status}"
        };
    }

    private static string SocksFailureReason(byte replyCode) => replyCode switch
    {
        0x01 => "General SOCKS server failure",
        0x02 => "Connection not allowed by ruleset",
        0x03 => "Network unreachable",
        0x04 => "Host unreachable",
        0x05 => "Connection refused",
        0x06 => "TTL expired",
        0x07 => "Command not supported",
        0x08 => "Address type not supported",
        _ => "Connection rejected"
    };

    private byte[] BuildUpstreamRequest(string request) =>
        BuildUpstreamRequest(request, username is not null && password is not null ? (username, password) : null);

    private static byte[] BuildUpstreamRequest(string request, (byte[] Username, byte[] Password)? credentials)
    {
        var header = Encoding.Latin1.GetBytes(request);
        if (credentials is not { } c) return header;
        var raw = new byte[c.Username.Length + 1 + c.Password.Length];
        try
        {
            c.Username.CopyTo(raw, 0);
            raw[c.Username.Length] = (byte)':';
            c.Password.CopyTo(raw, c.Username.Length + 1);
            var prefix = "Proxy-Authorization: Basic "u8;
            var encodedLength = Base64.GetMaxEncodedToUtf8Length(raw.Length);
            var output = new byte[header.Length + prefix.Length + encodedLength + 2];
            header.AsSpan(0, header.Length - 2).CopyTo(output);
            prefix.CopyTo(output.AsSpan(header.Length - 2));
            var status = Base64.EncodeToUtf8(raw, output.AsSpan(header.Length - 2 + prefix.Length, encodedLength), out var consumed, out var written);
            if (status != System.Buffers.OperationStatus.Done || consumed != raw.Length || written != encodedLength)
            { CryptographicOperations.ZeroMemory(output); throw new InvalidOperationException("Failed to encode upstream authentication."); }
            "\r\n\r\n"u8.CopyTo(output.AsSpan(header.Length - 2 + prefix.Length + written));
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(raw); CryptographicOperations.ZeroMemory(header); }
    }

    // Both directions of a tunnel share this deadline: activity on either side
    // renews it. The deadline limits stalled fixture connections, not total
    // transfer duration. Shutdown cancellation always takes precedence.
    private async Task CopyWithIdleDeadlineAsync(Stream source, Stream destination, CancellationTokenSource deadline)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                if (read == 0) return;
                deadline.CancelAfter(idleTimeout);
                await destination.WriteAsync(buffer.AsMemory(0, read), deadline.Token).ConfigureAwait(false);
                deadline.CancelAfter(idleTimeout);
            }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    private static async Task<string> ReadHeaderAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxHeaderBytes];
        var single = new byte[1];
        for (var count = 0; count < buffer.Length; count++)
        {
            if (await stream.ReadAsync(single, cancellationToken).ConfigureAwait(false) != 1) throw new EndOfStreamException();
            var value = single[0];
            if (value > 126 || (value < 32 && value is not (9 or 10 or 13))) throw new InvalidDataException("Invalid HTTP header byte.");
            if ((count > 0 && buffer[count - 1] == 13 && value != 10) || (value == 10 && (count == 0 || buffer[count - 1] != 13)))
                throw new InvalidDataException("Invalid HTTP line ending.");
            buffer[count] = value;
            if (count >= 3 && buffer[count - 3] == 13 && buffer[count - 2] == 10 && buffer[count - 1] == 13 && value == 10)
                return Encoding.ASCII.GetString(buffer, 0, count + 1);
        }
        throw new InvalidDataException("HTTP header too large.");
    }

    private sealed record Request(IPEndPoint? Destination, string? Hostname, int Port, bool IsConnect, string UpstreamRequest, string OriginRequest);

    private static Request ParseRequest(string header)
    {
        var lines = header.Split("\r\n", StringSplitOptions.None);
        if (lines.Length < 4 || lines.Length > MaxHeaderCount + 3 || lines[^1] != "" || lines[^2] != "") throw new InvalidDataException("Invalid request header.");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || first[2] != "HTTP/1.1" || first[0] is not ("GET" or "HEAD" or "CONNECT")) throw new InvalidDataException("Unsupported request.");
        if (first[1].Length == 0 || first[1].Any(c => c is <= ' ' or > '~' || c == '\\')) throw new InvalidDataException("Invalid request target.");
        var connect = first[0] == "CONNECT";
        string authority;
        string originTarget = "";
        if (connect) authority = first[1];
        else
        {
            if (!Uri.TryCreate(first[1], UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || !first[1].StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid target.");
            authority = uri.Authority;
            if (!string.Equals(first[1], uri.AbsoluteUri, StringComparison.Ordinal)) throw new InvalidDataException("Target must use canonical URL syntax.");
            originTarget = uri.PathAndQuery;
        }
        if (!Uri.TryCreate("http://" + authority, UriKind.Absolute, out var endpointUri) ||
            endpointUri.UserInfo.Length != 0 || endpointUri.AbsolutePath != "/" || endpointUri.Query.Length != 0 ||
            endpointUri.Fragment.Length != 0 || endpointUri.Port is < 1 or > 65535 || (connect && !HasExplicitPort(authority)))
            throw new InvalidDataException("Invalid endpoint.");
        var isControlledHostname = endpointUri.Host.Equals(ControlledFixtureHostname, StringComparison.Ordinal);
        IPAddress? ip = null;
        if (!isControlledHostname && (!IPAddress.TryParse(endpointUri.Host.Trim('[', ']'), out ip) || !IPAddress.IsLoopback(ip)))
            throw new InvalidDataException("Invalid endpoint.");
        if (connect)
        {
            var address = isControlledHostname ? ControlledFixtureHostname : ip!.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
            if (!string.Equals(authority, $"{address}:{endpointUri.Port}", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("CONNECT authority must use a canonical literal IP and port.");
        }
        var hostCount = 0;
        foreach (var line in lines.Skip(1).Take(lines.Length - 3))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[0] is ' ' or '\t' || line[..colon].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) throw new InvalidDataException("Invalid header field.");
            var name = line[..colon];
            if (name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                hostCount++;
                if (!string.Equals(line[(colon + 1)..].Trim(), authority, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Host mismatch.");
            }
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unsupported request header.");
        }
        if (hostCount != 1) throw new InvalidDataException("Host header required exactly once.");
        // Deliberately strip client headers, including credentials; this is a fixture gateway,
        // not a general-purpose HTTP implementation.
        var request = $"{first[0]} {first[1]} HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n";
        var origin = $"{first[0]} {originTarget} HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n";
        return new Request(ip is null ? null : new IPEndPoint(ip, endpointUri.Port), isControlledHostname ? ControlledFixtureHostname : null,
            endpointUri.Port, connect, request, origin);
    }

    private static bool HasExplicitPort(string authority)
    {
        var delimiter = authority.LastIndexOf(':');
        return delimiter > authority.LastIndexOf(']') && delimiter > 0 &&
            int.TryParse(authority.AsSpan(delimiter + 1), out var port) && port is >= 1 and <= 65535;
    }

    private static int ParseConnectStatus(string header)
    {
        var lines = header.Split("\r\n", StringSplitOptions.None);
        if (lines.Length < 3 || lines.Length > MaxHeaderCount + 3 || lines[^1] != "" || lines[^2] != "")
            throw new InvalidDataException("Invalid upstream response.");
        var parts = lines[0].Split(' ', 3, StringSplitOptions.None);
        if (parts.Length < 2 || parts[0] is not ("HTTP/1.0" or "HTTP/1.1") || parts[1].Length != 3 || parts[1].Any(c => !char.IsAsciiDigit(c)) ||
            parts[1].Any(c => !char.IsAsciiDigit(c)) || !int.TryParse(parts[1], out var code) || code is < 100 or > 599)
            throw new InvalidDataException("Invalid upstream status.");
        var lengths = 0;
        foreach (var line in lines.Skip(1).Take(lines.Length - 3))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[0] is ' ' or '\t' || line[..colon].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new InvalidDataException("Invalid upstream header.");
            var name = line[..colon];
            if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ambiguous CONNECT framing.");
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                (++lengths > 1 || line[(colon + 1)..].Trim() != "0"))
                throw new InvalidDataException("Ambiguous CONNECT length.");
        }
        return code;
    }

    private Task ConnectSocksAsync(Stream stream, Request target, CancellationToken token) =>
        ConnectSocksAsync(stream, target, username is not null && password is not null ? (username, password) : null, token);

    private static async Task ConnectSocksAsync(Stream stream, Request target, (byte[] Username, byte[] Password)? credentials, CancellationToken token)
    {
        var requiredMethod = credentials is null ? (byte)0 : (byte)2;
        await stream.WriteAsync(new byte[] { 5, 1, requiredMethod }, token).ConfigureAwait(false);
        var methodResponse = new byte[2];
        await stream.ReadExactlyAsync(methodResponse, token).ConfigureAwait(false);
        if (methodResponse[0] != 5) throw new InvalidDataException("Invalid SOCKS5 method response version.");
        if (methodResponse[1] != requiredMethod)
        {
            if (methodResponse[1] == 0xFF)
                throw new ProxyAuthenticationRejectedException("SOCKS5h 0xFF authentication rejected (invalid-credentials)");
            throw new IOException("SOCKS5 authentication method not selected.");
        }
        if (credentials is { } c)
        {
            var authentication = new byte[3 + c.Username.Length + c.Password.Length];
            try
            {
                authentication[0] = 1;
                authentication[1] = (byte)c.Username.Length;
                c.Username.CopyTo(authentication, 2);
                authentication[2 + c.Username.Length] = (byte)c.Password.Length;
                c.Password.CopyTo(authentication, 3 + c.Username.Length);
                await stream.WriteAsync(authentication, token).ConfigureAwait(false);
                var response = new byte[2];
                await stream.ReadExactlyAsync(response, token).ConfigureAwait(false);
                if (response[0] != 1) throw new InvalidDataException("Invalid SOCKS5 authentication response version.");
                if (response[1] != 0)
                    throw new ProxyAuthenticationRejectedException($"SOCKS5h 0x{response[1]:X2} authentication rejected (invalid-credentials)");
            }
            finally { CryptographicOperations.ZeroMemory(authentication); }
        }
        var address = target.Hostname is null ? target.Destination!.Address.GetAddressBytes() : Encoding.ASCII.GetBytes(target.Hostname);
        var request = new byte[6 + address.Length + (target.Hostname is null ? 0 : 1)];
        request[0] = 5;
        request[1] = 1;
        request[3] = target.Hostname is not null ? (byte)3 : target.Destination!.AddressFamily == AddressFamily.InterNetwork ? (byte)1 : (byte)4;
        if (target.Hostname is not null) request[4] = (byte)address.Length;
        address.CopyTo(request, target.Hostname is null ? 4 : 5);
        request[^2] = (byte)(target.Port >> 8);
        request[^1] = (byte)target.Port;
        await stream.WriteAsync(request, token).ConfigureAwait(false);
        var reply = new byte[4];
        await stream.ReadExactlyAsync(reply, token).ConfigureAwait(false);
        if (reply[0] != 5 || reply[2] != 0) throw new IOException("SOCKS5 connection rejected.");
        if (reply[1] != 0)
            throw new UpstreamProxyStatusException($"SOCKS5h 0x{reply[1]:X2} ({SocksFailureReason(reply[1])}) — 502 Bad Gateway");
        var length = reply[3] switch
        {
            1 => 4,
            4 => 16,
            3 => await ReadSocksDomainLengthAsync(stream, token).ConfigureAwait(false),
            _ => throw new InvalidDataException("Invalid SOCKS5 address type.")
        };
        var remainder = new byte[length + 2];
        await stream.ReadExactlyAsync(remainder, token).ConfigureAwait(false);
    }

    private static async Task<int> ReadSocksDomainLengthAsync(Stream stream, CancellationToken token)
    {
        var length = new byte[1];
        await stream.ReadExactlyAsync(length, token).ConfigureAwait(false);
        return length[0] != 0 ? length[0] : throw new InvalidDataException("Invalid SOCKS5 address length.");
    }

    private static int ValidateForwardResponse(string header)
    {
        var lines = header.Split("\r\n", StringSplitOptions.None);
        if (lines.Length < 3 || lines.Length > MaxHeaderCount + 3) throw new InvalidDataException("Invalid upstream response.");
        var parts = lines[0].Split(' ', 3, StringSplitOptions.None);
        if (parts.Length < 2 || parts[0] is not ("HTTP/1.0" or "HTTP/1.1") || parts[1].Length != 3 ||
            !int.TryParse(parts[1], out var status) || status is < 200 or > 599)
            throw new InvalidDataException("Invalid upstream status.");
        var contentLengths = 0;
        var transferEncodings = 0;
        foreach (var line in lines.Skip(1).Take(lines.Length - 3))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[0] is ' ' or '\t' || line[..colon].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new InvalidDataException("Invalid upstream header.");
            var name = line[..colon];
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                contentLengths++;
                var value = line[(colon + 1)..].Trim();
                if (value.Length == 0 || value.Any(c => !char.IsAsciiDigit(c)) || !ulong.TryParse(value, out _))
                    throw new InvalidDataException("Invalid response length.");
            }
            if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                transferEncodings++;
                if (!line[(colon + 1)..].Trim().Equals("chunked", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unsupported response transfer encoding.");
            }
        }
        if (contentLengths > 1 || transferEncodings > 1 || (contentLengths != 0 && transferEncodings != 0))
            throw new InvalidDataException("Ambiguous response framing.");
        return status;
    }

    public ValueTask DisposeAsync()
    {
        lock (disposeLock) return new ValueTask(disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref disposed, 1);
        stopping.Cancel();
        listener.Stop();
        await acceptLoop.ConfigureAwait(false);
        await Task.WhenAll(connections.Values).ConfigureAwait(false);
        GatewayRoute? finalRoute;
        lock (routeGate)
        {
            finalRoute = currentRoute;
            currentRoute = null;
        }
        finalRoute?.RetireAndRelease();
        // Continuations release slots; avoid disposing the semaphore while one can still run.
        if (username is not null) CryptographicOperations.ZeroMemory(username);
        if (password is not null) CryptographicOperations.ZeroMemory(password);
        stopping.Dispose();
    }
}
