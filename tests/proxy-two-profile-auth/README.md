# Authenticated two-profile loopback observer

This development-only observer launches the actual packaged WebView2 MainForm
twice with distinct fresh synthetic profile GUIDs, separate IPv4 loopback HTTP
upstreams and distinct loopback origins. It uses each profile's actual proxy
settings UI to save random synthetic credentials, Test, Apply, and request a
fixture page. The fixture positive controls verify each correct credential;
swapping the other fixture's credential must return 407 without an origin
receipt. No credential is printed or passed on the command line.

For each profile, a fresh destination response title shown in that window is
correlated with the correct upstream-to-origin socket port. Upstream fixtures
independently record if the other profile's synthetic credential appears; no
new such observation may occur after the swapped-credential controls. These
are scoped observations of test-owned fixtures, not authenticated process
attribution, proof against arbitrary credential leaks, security isolation,
native containment, or unrestricted cross-profile traffic analysis. Loopback
health checks can cause additional same-route fixture traffic.

Use only an independently verified packaged candidate and an authorized
Windows desktop. Build offline with the empty-source configuration:

```powershell
dotnet restore tests/proxy-two-profile-auth/ProxyTwoProfileAuth.csproj --configfile tests/proxy-two-profile-auth/NuGet.Config -p:NuGetAudit=false
dotnet build tests/proxy-two-profile-auth/ProxyTwoProfileAuth.csproj -c Release --no-restore -p:NuGetAudit=false
.\tests\proxy-two-profile-auth\bin\Release\net10.0-windows\ProxyTwoProfileAuth.exe <absolute-verified-application-path>
```

UI operations have individual five-second deadlines and 40-second state waits.
After any observation failure or timeout the observer requests no further
window close and does not terminate either application; it reports their PIDs
and leaves profile data untouched. Fixtures stop when the observer exits.
Both applications are closed only after all observations pass; their zero
exit codes and profile locks available after exit do not distinguish deliberate
lease release from operating-system handle release at process exit.
