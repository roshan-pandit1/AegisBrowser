# Experimental loopback proxy fixtures

This standalone fixture exercises only test-owned IPv4 loopback sockets. It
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
