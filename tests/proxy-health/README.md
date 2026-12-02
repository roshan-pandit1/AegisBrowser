# Experimental local proxy health probe

`ExperimentalProxyHealthProbe.CheckAsync` performs one bounded HTTP request
through an already running loopback gateway to a caller-supplied literal
loopback destination. The gateway's existing allowlist still applies. It never
accepts a hostname, starts a listener, performs destination DNS resolution,
collects credentials, or emits response bodies or exception messages.

`ResponseObserved` means only that the probe received a syntactically valid
non-502 HTTP status. A proxy or other intermediary may have generated it; it
is not proof that the controlled destination saw a request. `ProxyFailure`
means a 502 response was observed and does not identify its origin or cause.
In particular, the gateway's concurrently mutable `LastFailure` does not
authenticate attribution of a 502 to this particular request. Health and
authentication indicators require appropriate independent fixture evidence.
Timeout and cancellation are explicit and the entire operation has a bounded
deadline. This helper is not a monitoring scheduler, an authorization token,
or an OS networking boundary.

The test executable starts only synthetic loopback fixtures, and does not
launch a browser. One fake upstream returns 200 without contacting its allowed
destination to verify that the result is not called route verification. The
IPv6 case tests formatting to the fake upstream; it does not prove IPv6
destination connectivity. Execute offline using the repository-pinned SDK:

```powershell
dotnet restore tests/proxy-health/ProxyHealthTests.csproj --configfile tests/proxy-health/NuGet.Config -p:NuGetAudit=false
dotnet run --project tests/proxy-health/ProxyHealthTests.csproj -c Release --no-restore
```
