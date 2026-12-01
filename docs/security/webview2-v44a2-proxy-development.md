# V4.4A.2 synthetic proxy development

This remains a development-only, controlled-loopback feature. Protected-proxy
profiles remain blocked; Release A and Release B remain NO_GO. The gateway is
not an OS network boundary, and no claim is made about DNS, UDP, QUIC, WebRTC,
background traffic or browser subprocess containment.

The existing V4.4A checkpoint is `1ce0dae039b462e9f207314dd9ae900813b75811`,
directly after the reviewed `3a6a1aed4cef437df6108dde4b844026af595539`.
The pre-existing V4.4A candidate's 260 files matched its local manifest;
manifest SHA-256 is `668C1634F5C0CE9FF3B1FDA816D314BCAF17DCEEFA181449C5E6913DFAC4DF31`.
This local manifest is not an independently authenticated signature. Prior
successful and failed evidence remains described in the V4.4A record.

The MainForm synthetic profile now exposes a proxy settings dialog. It saves
one configuration per synthetic profile using the existing repository and
DPAPI CurrentUser vault. Test, Apply and Disconnect use only a literal
loopback upstream and the fixture destination port supplied via
`AEGIS_EXPERIMENTAL_PROXY_DESTINATION_PORT`. Ordinary saved hostnames and
addresses can be stored, but cannot be connected by this development path.
Edited fields must be saved before Test or Apply. Saving an edit first blocks
and drains an active or direct synthetic browser; a saved required proxy never
silently starts a direct synthetic session on reopening. Saved settings cannot
be combined with the legacy upstream environment override.

Apply blocks navigation, closes controls sequentially, waits for each observed
browser-process exit, stops the old gateway, starts a fresh gateway, requires a
bounded controlled-fixture response, rereads the saved revision, and creates a
new browser environment. Disconnect retains a blocked state. A failed or
unobserved step remains blocked. Old connections and tabs are closed, not
transferred. The profile lease is held throughout. Process-exit events are
observations rather than complete proof of native quiescence; initialization
failure or an event missed before PID capture can leave a transition blocked.
No OS-enforced prevention of direct or background traffic is implied.

The gateway supports HTTP and HTTPS upstream Basic authentication, CONNECT,
SOCKS5 no-auth and username/password, IPv4/IPv6 loopback literals, bounded
concurrency, cancellation and deadlines. A single reserved synthetic hostname
can optionally be forwarded without local destination DNS resolution, only for
an explicitly approved fixture port. The test-owned upstream must map it to the
fixture: the gateway cannot independently enforce upstream resolution. Client
credentials and ambiguous request framing are rejected. Normal TLS certificate
and identity validation remain enabled. Successful trusted HTTPS upstream and
destination-TLS tests remain NOT_RUN until an already authorized trusted
fixture is available; the untrusted-upstream negative fixture is separate.

The proxy test is an on-demand bounded local probe, not a continuous monitor.
It reports a response or sanitized failure; an HTTP response can be fabricated
by the upstream and does not prove the destination received it. Authentication
failure attribution from the gateway's shared last-failure field is not
request-specific under concurrency. Independent destination observers are
required for a route-verification result. See
`webview2-v44a2-credential-binding.md` for credential lifetime and same-user
limitations. Credentials are not passed in arguments or deliberately logged;
immutable managed strings cannot be guaranteed erased.

Independent synthetic gateway contexts have been exercised with separate
credentials and destination observations. Two simultaneous actual WebView2
profile environments, general destination routing, general proxy profiles,
periodic health monitoring, browser-level DNS/UDP containment and full
functional acceptance remain unqualified. The gateway currently limits each
username and password to 255 encoded bytes even for HTTP Basic; the editor and
vault may accept longer values that the development gateway cannot apply.

## Current development evidence

The local UI-free or loopback checks reported 59 gateway, 10 health, 241 proxy
state, 17 synthetic-settings, 18 credential-binding, eight untrusted HTTPS
upstream, 337 transferred, 49 lifecycle, 49 V4.1 and 12 offline storage-helper
checks. The settings and credential suites require the Windows user DPAPI
profile; their sandboxed attempts failed before the same synthetic tests were
rerun successfully with authorized DPAPI access. These are not browser security
qualification. A MainForm settings UI run failed before observing the dialog;
the retained trace is `artifacts/proxy-settings-uia-906884f4f1ce438d968cf58c38be4ce6.log`.
A second UIA observer stalled after its direct canary; its process and trace
were retained. A later r3 packaged run reached the settings dialog but the
observer failed on an unsupported spinner pattern before Save. No success
should be inferred from those attempts.

The r4 development ZIP is
`artifacts/AegisBrowser-V44A2-development-20261130-r4.zip`, 207,826,091 bytes,
SHA-256 `E7BE605A1352674559C6AD906365F5BDF3EED779E4AEFBEA04DE4C510B508ECC`.
All 273 payload members and its embedded manifest were hashed. Manifest SHA-256:
`F8C2FD695A3BB31C0DDCD8AEF7F57F84AF1A690993D875E0F2EC2689EAB67E7A`.
The package contains the status as it stood before these results were appended.
The binaries are a development build from the uncommitted working tree; hashes
in the manifest identify the selected source files and compiled components.

In one actual r4 packaged MainForm run, a direct destination canary was
observed, synthetic HTTP credentials were saved, and Test, Apply and a
subsequent WebView2 navigation were each observed at the authenticated
test-owned upstream and independently at the destination. Apply recreated the
browser. These are partial functional observations, not containment evidence.
The overall run is FAIL/INCOMPLETE: the forwarding fixture rejected an
unexpected request target before the Disconnect and lease-reopening checks.
The exact target was not logged; its cause is unknown. Normal application close
and exit code zero were observed during cleanup, but profile lease release was
not checked. The observer's own exit code was unavailable. The sanitized output
and error evidence is retained under
`artifacts/proxy-settings-uia-r4-5df4a0c86d524a5f9338805b9885674d.*.log`.
The fixture was subsequently changed to count and return 403 for unknown
request paths without forwarding them; that change passed synthetic checks but
has not been validated by repeating the packaged-app run.
