# Web compatibility and standard developer proxy

Choose **WebCompatibility** in Privacy settings and restart the profile, or select
the preset when creating a profile. The preset allows ordinary web resources,
turns off tracking prevention and third-party cookie restrictions, and leaves
WebGL, remote fonts and the viewport unrestricted. Existing network rule text is
kept for use if another mode is selected.

For a single launch, `AegisBrowser.exe --profile=Personal --preset=compat`
overrides the profile's saved preset. Saving settings in the Privacy window will
persist the selected settings.

For per-profile GUI configuration, open **More ▾ → Proxy settings** inside a
running profile (or **Proxy settings** in the Profile Manager when closed) to
configure **No saved proxy (browser defaults)**, **HTTP**, **HTTPS**, or
**SOCKS5h** with optional Windows DPAPI-protected credentials. Standard profiles
bind their WebView2 environment to a per-profile `LoopbackProxyGateway`, so
saving changes in Proxy settings hot-swaps the upstream endpoint and credentials
in real time for all new connections without restarting Aegis Browser, and
updates the main window status bar and `https://aegis-diagnostics.invalid/`
immediately. If a saved proxy fails validation, DPAPI decryption, or DNS
resolution, the gateway enters fail-closed `502 Bad Gateway` mode rather than
falling back to a direct connection.

For a single launch override, `AegisBrowser.exe --profile=Personal --dev-proxy-url=http://127.0.0.1:8080`
starts a fixed per-profile loopback gateway that takes precedence over any saved
GUI proxy for that session. CLI `--dev-proxy-url` upstream URLs may use `http`, `https`,
`socks5`, or `socks5h`, with an explicit port, a literal IPv4 or IPv6 address,
and no embedded credentials. A CLI proxy hostname is rejected to avoid a local DNS
lookup. HTTPS validates the upstream certificate against the IP address, which
must appear in the certificate's subject alternative names. Both SOCKS schemes
send destination hostnames to the upstream for resolution.

For authentication, set an environment variable to `user:password` and pass its
name (not its value) with `--dev-proxy-auth-env=AEGIS_PROXY_AUTH`. For example,
launch with `--dev-proxy-url=socks5h://127.0.0.1:1080 --dev-proxy-auth-env=AEGIS_PROXY_AUTH`.
The password may contain colons; both fields must be nonempty and at most 255
UTF-8 bytes. HTTP Basic credentials are sent to the upstream on forward requests
and CONNECT; SOCKS uses username/password authentication. Use HTTPS when HTTP
proxy credentials need transport encryption; SOCKS5 itself does not encrypt them.

Forward HTTP requests use a separate connection per request so each request is
authenticated and routed independently. Client-supplied proxy authorization and
proxy-connection headers are stripped. For HTTP forwarding, the upstream proxy
must consume the gateway's own Proxy-Authorization header rather than forward it
to the destination, as required by HTTP proxy semantics.

The browser is launched with host resolver rules blocking names other than the
loopback gateway, QUIC/HTTP3 UDP disabled (`--disable-quic`), DNS prefetching
disabled (`--dns-prefetch-disable`), and non-proxied WebRTC UDP disabled
(`--force-webrtc-ip-handling-policy=disable_non_proxied_udp`). These settings do
not provide operating-system network containment or prove that all other
processes and platform services are leak-free.

The gateway returns HTTP 502 when it cannot establish a response. A connection
that has already started a response is closed if the upstream drops, and a
connection above the gateway's capacity is closed. Authentication failures do
not fall back to a direct connection.

This is a standard application proxy with no OS kill switch. Other local
processes can connect to the loopback listener while it is running. It does not
authorize a protected-proxy profile or provide operating-system containment.

Regional QA settings (`QA time zone`, `QA locale`, `QA Accept-Language`,
`QA latitude`, and `QA longitude`) can be edited per profile, and
`--qa-timezone=`, `--qa-locale=`, `--qa-lat=`, and `--qa-lon=` are parsed as
launch overrides. Configured overrides apply before navigation across main
frames, iframes, and Web Workers (`DedicatedWorker`, `SharedWorker`, and
`ServiceWorker`) on the installed WebView2 Evergreen Runtime, and fail closed
by closing the view if preflight verification or paused worker attachment fails.
