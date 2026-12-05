# Web compatibility and standard developer proxy

Choose **WebCompatibility** in Privacy settings and restart the profile, or select
the preset when creating a profile. The preset allows ordinary web resources,
turns off tracking prevention and third-party cookie restrictions, and leaves
WebGL, remote fonts and the viewport unrestricted. Existing network rule text is
kept for use if another mode is selected.

For a single launch, `AegisBrowser.exe --profile=Personal --preset=compat`
overrides the profile's saved preset. Saving settings in the Privacy window will
persist the selected settings.

For a single launch, `AegisBrowser.exe --profile=Personal --dev-proxy-url=http://127.0.0.1:8080`
starts a per-profile loopback gateway. Upstream URLs may use `http`, `https`,
`socks5`, or `socks5h`, with an explicit port and no embedded credentials.
HTTPS validates the upstream certificate and hostname. Both SOCKS schemes send
destination hostnames to the upstream for resolution; the gateway resolves only
the proxy host locally.

For authentication, set an environment variable to `user:password` and pass its
name (not its value) with `--dev-proxy-auth-env=AEGIS_PROXY_AUTH`. For example,
launch with `--dev-proxy-url=socks5h://127.0.0.1:1080 --dev-proxy-auth-env=AEGIS_PROXY_AUTH`.
The password may contain colons; both fields must be nonempty and at most 255
UTF-8 bytes. HTTP Basic credentials are sent to the upstream on forward requests
and CONNECT; SOCKS uses username/password authentication. Use HTTPS when HTTP
proxy credentials need transport encryption; SOCKS5 itself does not encrypt them.

Forward HTTP requests use a separate connection per request so each request is
authenticated and routed independently.

The gateway returns HTTP 502 when it cannot establish a response. A connection
that has already started a response is closed if the upstream drops, and a
connection above the gateway's capacity is closed. Authentication failures do
not fall back to a direct connection.

This is a standard application proxy with no OS kill switch. Other local
processes can connect to the loopback listener while it is running. It does not
authorize a protected-proxy profile or provide operating-system containment.
