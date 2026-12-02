using System.Net;

namespace AegisBrowser.Core;

/// <summary>Explicit, development-only choice between literal loopback families.</summary>
public static class ExperimentalProxyLoopbackOptions
{
    // No caller-supplied address is parsed; any unrecognized value is an
    // error. This chooses a fixture family and does not provide containment.
    public static IPAddress Address(string? ipv6OptIn) => ipv6OptIn switch
    {
        null => IPAddress.Loopback,
        "1" => IPAddress.IPv6Loopback,
        _ => throw new ArgumentException("The experimental IPv6 option must be omitted or set to 1.")
    };
}
