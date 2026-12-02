# Experimental loopback proxy fixtures

This standalone fixture exercises only test-owned IPv4 or IPv6 loopback sockets. It
records an independent direct canary, upstream and destination observations,
and source-port correlation. The CONNECT case checks opaque byte tunneling;
it does not claim that TLS was exercised. SOCKS5 tests use throwaway in-memory
credentials and do not print them. Offline and rejected cases compare the
destination count through completion of the attempted request; they do not
prove absence of other traffic or OS network containment.

Run with the repository-pinned SDK and already-cached packages:

```powershell
dotnet restore tests/proxy-gateway-loopback/ProxyGatewayLoopback.csproj --configfile tests/proxy-gateway-loopback/NuGet.Config
dotnet run --project tests/proxy-gateway-loopback/ProxyGatewayLoopback.csproj -c Release --no-restore
```

The optional `--mainform <absolute executable path>` mode starts the actual
experimental MainForm with a fresh synthetic profile and test-only port
configuration. It uses UI Automation to invoke the proxy fixture action and
closes the application normally. A timeout or unavailable UI Automation is a
test failure, not evidence of routing. It does not terminate processes or alter
trust or operating-system policy. Run only on an authorized Windows desktop.
After an observation failure or deadline, the observer leaves the application
running and reports its PID; the observer's loopback fixtures stop on exit.
The process must not be terminated automatically. A file lock available after
process exit may have been released by Windows, so it does not independently
prove an orderly lease release before process exit.

`--settings-socks5-invalid <absolute executable path>` uses a fresh synthetic
profile and deliberately incorrect synthetic credentials. It observes SOCKS
authentication rejection during Test and Apply, then checks that the fixture
destination receives no request and that the synthetic document is absent for
a two-second observation. It does not establish OS network containment, and it
does not authenticate request ownership from the observed correlation.

`--settings-ipv6 <absolute executable path>` is a mode that
uses the actual managed proxy settings UI with a fresh synthetic profile, an
IPv6-only `::1` HTTP upstream listener, synthetic authentication, and a
separate IPv4-loopback destination. It requires a fresh page-title response
marker in the application UI, a matching upstream-to-origin socket source port,
and three accepted `::1` upstream connections for Test, Apply and navigation.
Markers and socket correlations do not authenticate application ownership.
The IPv6 observation concerns the gateway-to-upstream hop; the browser-to-
gateway connection is separate.
An unobserved or timed-out step is inconclusive and leaves the application
untouched. It does not test an IPv6 destination, SOCKS5 over IPv6, or network
containment. Build offline with the empty-source NuGet configuration above.
The intended command, only in an environment that authorizes the observer, is:

```powershell
.\tests\proxy-gateway-loopback\bin\Release\net10.0-windows\ProxyGatewayLoopback.exe --settings-ipv6 C:\Users\rosha\AegisBrowser\artifacts\webview2-v44a3-development-20261130r1\app\AegisBrowser.exe
```

An earlier invocation of this observer was blocked by Windows Application
Control in a restricted context. Do not substitute a launcher or executable
to work around that decision. Obtain an authorized environment before running
the mode. No execution-policy or Windows security-policy changes are implied.

`--settings-ipv6-all <absolute executable path>` is a prepared mode for both
browser-to-gateway and approved destination IPv6 loopback. It starts the actual
experimental MainForm with `AEGIS_EXPERIMENTAL_PROXY_GATEWAY_IPV6=1` and
`AEGIS_EXPERIMENTAL_PROXY_DESTINATION_IPV6=1`, a fresh synthetic profile, an
IPv4 loopback HTTP upstream and an IPv6-only `::1` origin. When each option is
absent its address stays IPv4; values other than exactly `1` fail initialization.
No arbitrary gateway or destination address is accepted. A fresh destination
marker shown in the application UI is correlated with an independently
observed upstream-to-origin source port. Correlation does not authenticate
process or dispatch ownership or establish OS network containment. The observer
leaves a still-running application intact after a failed or uncertain action.
Execution against the new packaged candidate remains NOT_RUN until observed.

The `--switch-unavailable <absolute executable path>` mode starts two
test-owned loopback proxy fixtures, confirms the alternate port refuses a
connection after stopping that fixture, and asks the actual MainForm to switch
to it. It expects the blocked status and no synthetic document, invokes the
fixture action, and checks for no destination or old-proxy receipt over a
two-second observation window. A response count from the original proxy can
include a periodic health check, so the count alone does not authenticate a
browser-originated request. The synchronous UI Automation invoke calls do not
have individual deadlines; if an observer stalls, do not terminate the
application or count the test as passed. The observation is not a network
containment test.

The optional `controlledHostnamePort` gateway argument permits only the fixed
`aegis-proxy-fixture.invalid` name at an already approved loopback fixture port.
It is disabled by default. The gateway forwards this literal hostname to the
upstream without resolving it locally. The test-owned upstream maps that name
directly to a test-owned loopback listener; the gateway cannot verify how a
different upstream resolves or routes the name. It is not an OS containment
mechanism or a guarantee that untrusted upstream resolution remains on loopback.
The tests independently observe HTTP forward, CONNECT and authenticated SOCKS5
domain forwarding, and verify that other names and default-disabled access are
rejected before the upstream receives a request.
