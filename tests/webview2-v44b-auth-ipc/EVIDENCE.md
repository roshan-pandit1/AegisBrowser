# Authenticated synthetic gateway IPC observation

The isolated tests were run offline on Windows x64 using fresh local loopback
proxy and destination fixtures. No browser profile, WFP policy or public
network destination was used. The following processes naturally exited; no
process was forcibly terminated.

```
dotnet run --project tests/webview2-v44b-auth-ipc/GatewayAuthenticatedTests.csproj -c Release --no-restore -p:NuGetAudit=false -- C:\Users\rosha\AegisBrowser\AegisBrowser.GatewayDev\bin\Release\net10.0\AegisBrowser.GatewayDev.exe
OBSERVED synthetic gateway worker pid=14948
OBSERVED controller-loss synthetic worker pid=12796
GATEWAY_AUTH_UNIT_CHECKS=9 GATEWAY_AUTH_RUNTIME_CHECKS=9
```

The run checked bootstrap validation, transcript role and nonce binding,
session/process-instance changes, successful named-pipe authentication,
controlled loopback proxy/origin response, live-child disposal reporting,
idempotent stop, confirmed normal exit, and intentional controller pipe EOF
returning nonzero code 6. The checks do not establish a trusted executable
publisher, resist malicious same-user process memory/handle access, prove
bounded disposal under arbitrary OS failure, or authorize a protected profile.
The logged PIDs are historical observations, not durable identity or evidence
of current process state.

| Observed file | SHA-256 |
| --- | --- |
| Gateway worker executable | `19E755CDDE72FE7982FC3CE3156971D73A9480B07F8B4E3017D4D0569B33BC52` |
| Gateway worker managed DLL | `CA03137B2CE21678F530021939DF352F6EF88F20BB2A9BC71904FFE4BA05E274` |
| Test executable | `B42F5CB9ED5D44135114B4AB8D9D083176DB25A1283337D5C4F3A8FE64FB6B8D` |
| Test managed DLL | `A73C0404AF33AE41B78A542D223E756EA39CA916904F2E134C4C32C34301E27F` |
| `GatewayAuthenticatedIpc.cs` | `B18E0BA25FACD8B3E8B492920F839A218AFD8C00501B7DFF1AC550011E491EE4` |
| `GatewayAuthenticatedSupervisor.cs` | `623A1F8B8D846A7E4797DAF10F2CF43ED8323FAED2334F0E5A5DF4CAA27ECA38` |
| `Program.cs` (worker) | `3C392D0679A6555E1F6B9039F94CFA32B2F591F644F71E17763244347D40A8D2` |

A separate final rerun after the journal/core rebuild again reported nine unit
and nine runtime checks; synthetic worker PIDs 13268 and 12820 were observed
and exited naturally within that test. The retained output is
`artifacts/v44b2-auth-ipc-20261201-final.log`, SHA-256
`E677BF87BE6ED61CEDEDC1DFD2E82F56213A405C74F14C3821B9B423A9A1CC45`.
That run's worker managed DLL SHA-256 was
`D4C1D3BF7E2AED3460E7AE9400C4F7228632E2B8B34566FABA1D7F7D35387854`,
its core DLL SHA-256 was
`437B9402A62EE8E735E22EE201DD68237BFEA5F97322D275BFB20B4A2C4C8053`,
and its test managed DLL SHA-256 was
`A73C0404AF33AE41B78A542D223E756EA39CA916904F2E134C4C32C34301E27F`.
