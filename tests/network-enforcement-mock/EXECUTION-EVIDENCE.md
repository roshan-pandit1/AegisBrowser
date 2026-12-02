# Network enforcement mock execution evidence

The source-linked mock suite was run offline before the final review fixes and
reported `NETWORK_ENFORCEMENT_MOCK_CHECKS=63`. Its earlier source and binary
hashes were not captured at that point, so the passing result must not be
attributed to an independently identified current binary. It was a simulation,
not Windows network enforcement.

Subsequent edits added rejection of a previously used generation after shutdown,
blocking on gateway failure while Armed, three regression assertions for these
cases, and explicit TCP/UDP-only and synchronous-backend limitations. The
following command attempted to run the rebuilt current mock helper with
process-scoped telemetry/certificate/global-tool-path controls:

```powershell
dotnet run --project tests/network-enforcement-mock/NetworkEnforcementMock.csproj -c Release --no-restore -p:NuGetAudit=false
```

The command exited 1 before test code executed. Its process-start error was:
`An Application Control policy has blocked this file.` The newly added
assertions are NOT_RUN. No alternate launcher, policy change or bypass was used.
A subsequent offline `dotnet build` succeeded with zero warnings and errors.

After that final build, at 2026-12-01 07:05 +05:30, the SHA-256 identities
were:

| File | SHA-256 |
| --- | --- |
| `AegisBrowser.Core/NetworkKillSwitch.cs` | `90AB493278B7ACE77467AFF3D65E6F35EFF7687729054E2C6FCD4B3BC0121083` |
| `AegisBrowser.Core/NetworkEnforcementPolicy.cs` | `653B6F42BA01B5DE8C5558462A148A89C11CB120CE448A9E1C2E780FB1710D7A` |
| `tests/network-enforcement-mock/Program.cs` | `492D682A6C73E654736BF2C1E19EADE01338F3256A503E8A7AED7D34958E737E` |
| `tests/network-enforcement-mock/bin/Release/net10.0/NetworkEnforcementMock.exe` | `0A135DFFA7B9B0156FDB5BDB6205AA3B17D30AB30A84EF47C0C1FF50754CCA81` |
| `tests/network-enforcement-mock/bin/Release/net10.0/NetworkEnforcementMock.dll` | `F8DFE00A3571E42D97183FC651C9CCE4CBB371365417F506A79CCD38638F2F33` |

The executable path in the error was the same as the final-build executable
path above, but a separate pre-attempt executable hash was not captured. The
current helper requires an independently authorized environment or approved
signing/policy procedure before it can be executed and assessed.
