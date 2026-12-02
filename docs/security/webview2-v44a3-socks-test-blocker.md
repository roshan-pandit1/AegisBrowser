# SOCKS5 acceptance helper execution blocker

On 2026-12-01 the following local offline command was attempted from the
repository in the restricted execution context, with .NET telemetry,
ASP.NET certificate generation and global-tool-path changes disabled in the
process environment:

```powershell
dotnet run --project tests/proxy-gateway-loopback/ProxyGatewayLoopback.csproj -c Release --no-restore -p:NuGetAudit=false -- --socks-fixture-selftest
```

The command exited 1 before the helper code ran, with this process-start error:

> An Application Control policy has blocked this file.

Blocked executable:
`tests/proxy-gateway-loopback/bin/Release/net10.0-windows/ProxyGatewayLoopback.exe`;
SHA-256 `326A48AD18C03A9D5A39C1C4AC159BA6DD6F079D738DA0E8E555CF986C8E5F06`.
The separately compiled managed DLL SHA-256 was
`67FC1E50BF9677E177EF9CFBC491C751F046AF443B70FCBE983C8A00A3D8448C`;
the relevant source file SHA-256 was
`D42E3EB31196ACDA33242CCCC351BEAE14CC538AB1C2E6C1589C6F1768B89D4D`.
A separate offline build completed with zero warnings and errors. This does
not establish whether the policy restriction applies outside this execution
context. No policy or security setting was changed, and no alternate launcher
was used to evade the block.

The earlier two-connection valid-credential fixture self-test ran before the
new negative cases were added. The new wrong-credential and unapproved
destination fixture checks and actual browser SOCKS5 acceptance are BLOCKED;
they must not be represented as PASS. The new observer correlates a fresh
response title visible in the candidate UI with the synthetic SOCKS
upstream-to-origin source port; that correlation is not authenticated browser
ownership. It checks absence of the HTTP Proxy-Authorization header at the
origin, not complete credential redaction.

Remediation requires an independently authorized environment in which this
exact helper is permitted to run, or an authorized signed/approved helper
under that environment's existing Application Control procedures. Reverify its
hash and the packaged application, then rerun the self-tests and the controlled
browser observer. Policy changes or other means of evading the block were not
authorized in this run.
