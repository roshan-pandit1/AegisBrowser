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
starts a per-profile loopback gateway. HTTP and HTTPS upstream proxy URLs with
an explicit port and without credentials are supported. HTTPS validates the
upstream certificate and hostname. The gateway forwards browser requests to the
upstream and returns HTTP 502 when it cannot establish a response; a connection
that has already started a response is closed if the upstream drops.

This is a standard application proxy with no OS kill switch. Other local
processes can connect to the loopback listener while it is running. It does not
authorize a protected-proxy profile or provide operating-system containment.
