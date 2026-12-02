using System.Net;
using System.Net.Sockets;

namespace AegisBrowser.Core;

// These are proposed policy inputs, not an attestation that Windows enforces
// them. In particular, PID, creation time, executable and caller-supplied IDs
// are not authenticated process identity, and ALE app-ID filters alone do not
// identify a particular WebView2 session or its descendants.
public sealed record EnforcementProcessClaim(int Pid, long CreationTimeUtcTicks,
    Guid InstanceId, string ExecutablePath, string IsolationScope)
{
    public void Validate()
    {
        if (Pid <= 0 || CreationTimeUtcTicks <= 0 || InstanceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(ExecutablePath) || !Path.IsPathFullyQualified(ExecutablePath) ||
            string.IsNullOrWhiteSpace(IsolationScope) || IsolationScope.Length > 256 ||
            IsolationScope.Any(char.IsControl))
            throw new ArgumentException("A complete process-instance claim and isolation scope are required.");
    }
}

public enum EnforcementTransport { Tcp, Udp }
public enum EnforcementAddressFamily { IPv4, IPv6 }
public enum EnforcementPrincipal { Browser, Gateway }
public enum EnforcementDisposition { Permit, Deny }

// IPAddress instances contain a mutable ScopeId for IPv6. Store a canonical
// string instead, and recreate it when validation requires an IPAddress.
public sealed record EnforcementEndpoint
{
    public string Address { get; }
    public int Port { get; }
    public EnforcementAddressFamily Family { get; }
    public EnforcementTransport Transport { get; }

    public EnforcementEndpoint(string address, int port, EnforcementTransport transport)
    {
        if (!Enum.IsDefined(transport) || !IPAddress.TryParse(address, out var ip) ||
            ip.IsIPv4MappedToIPv6 || port is < 1 or > 65535 ||
            ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
            ip.Equals(IPAddress.Broadcast) || ip.IsIPv6Multicast ||
            (ip.AddressFamily == AddressFamily.InterNetwork && (ip.GetAddressBytes()[0] == 0 || ip.GetAddressBytes()[0] >= 224)) ||
            (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0))
            throw new ArgumentException("A specific, unscoped literal IP endpoint is required.");
        Address = ip.ToString(); Port = port; Transport = transport;
        Family = ip.AddressFamily == AddressFamily.InterNetwork ? EnforcementAddressFamily.IPv4 :
            ip.AddressFamily == AddressFamily.InterNetworkV6 ? EnforcementAddressFamily.IPv6 :
            throw new ArgumentException("Unsupported address family.");
    }

    public bool IsLoopback => IPAddress.IsLoopback(IPAddress.Parse(Address));
}

public sealed record NetworkAuthorizationPolicy(Guid ProfileId, Guid BrowserSessionId,
    Guid ProxyGeneration, Guid FilterOwnerId, Guid OwnerInstanceId,
    EnforcementProcessClaim Browser, EnforcementProcessClaim Gateway,
    EnforcementEndpoint GatewayEndpoint, EnforcementEndpoint UpstreamEndpoint)
{
    public void Validate()
    {
        if (ProfileId == Guid.Empty || BrowserSessionId == Guid.Empty || ProxyGeneration == Guid.Empty ||
            FilterOwnerId == Guid.Empty || OwnerInstanceId == Guid.Empty)
            throw new ArgumentException("Profile, session, generation and owner identities are required.");
        ArgumentNullException.ThrowIfNull(Browser); ArgumentNullException.ThrowIfNull(Gateway);
        ArgumentNullException.ThrowIfNull(GatewayEndpoint); ArgumentNullException.ThrowIfNull(UpstreamEndpoint);
        Browser.Validate(); Gateway.Validate();
        if (Browser.InstanceId == Gateway.InstanceId || Browser.Pid == Gateway.Pid ||
            string.Equals(Browser.IsolationScope, Gateway.IsolationScope, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Browser and gateway require separately enforceable isolation scopes.");
        if (!GatewayEndpoint.IsLoopback || GatewayEndpoint.Transport != EnforcementTransport.Tcp)
            throw new ArgumentException("The browser gateway must be a specific loopback TCP endpoint.");
        if (UpstreamEndpoint.Transport != EnforcementTransport.Tcp)
            throw new ArgumentException("The current proxy gateway only supports a TCP upstream.");
        if (GatewayEndpoint == UpstreamEndpoint)
            throw new ArgumentException("The gateway and upstream endpoint cannot coincide.");
    }
}

// Abstract scoped intent, deliberately not a set of FWPM_FILTER0 structures.
// This is partial TCP/UDP-only intent: it is not a catch-all denial for ICMP or
// other IP protocols. Any backend must prove that its native conditions
// actually implement each scope, denial, priorities, and owner lifetime before
// use. These plans cannot isolate sessions sharing an application ID without
// stronger identity and do not constitute an unconditional default-deny policy.
public sealed record EnforcementRule(EnforcementPrincipal Principal, EnforcementDisposition Disposition,
    EnforcementAddressFamily Family, EnforcementTransport Transport, EnforcementEndpoint? RemoteEndpoint);

public sealed class NetworkFilterPlan
{
    public NetworkAuthorizationPolicy Policy { get; }
    public IReadOnlyList<EnforcementRule> Rules { get; }
    private NetworkFilterPlan(NetworkAuthorizationPolicy policy, EnforcementRule[] rules)
    { Policy = policy; Rules = Array.AsReadOnly(rules); }

    public static NetworkFilterPlan Create(NetworkAuthorizationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy); policy.Validate();
        var rules = new List<EnforcementRule>();
        foreach (var subject in Enum.GetValues<EnforcementPrincipal>())
        foreach (var family in Enum.GetValues<EnforcementAddressFamily>())
        foreach (var transport in Enum.GetValues<EnforcementTransport>())
            rules.Add(new(subject, EnforcementDisposition.Deny, family, transport, null));
        rules.Add(new(EnforcementPrincipal.Browser, EnforcementDisposition.Permit,
            policy.GatewayEndpoint.Family, policy.GatewayEndpoint.Transport, policy.GatewayEndpoint));
        rules.Add(new(EnforcementPrincipal.Gateway, EnforcementDisposition.Permit,
            policy.UpstreamEndpoint.Family, policy.UpstreamEndpoint.Transport, policy.UpstreamEndpoint));
        return new(policy, rules.ToArray());
    }
}
