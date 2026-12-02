# V4.4B.2 development candidate and verification

This is a development candidate, not a qualified network kill switch. No WFP
filters, firewall rules, drivers or privileged services were installed or
activated. Protected-proxy profiles remain blocked; Release A and Release B
remain NO_GO. The V4.4A.3 local checkpoint remains
`b887d7e8cd3c422127420308543da4ba2746b7a8`; V4.4B.2 source changes are
uncommitted.

The native compiler was initialized in the build process with the installed
`vcvars64.bat` because the tool shell did not inherit the user's developer
environment. MSVC 19.52.37029 x64, linker 14.52.37029 and Windows SDK
10.0.26100.0 compiled the WFP research supervisor with zero warnings. The
in-memory `--self-test` passed; no WFP, process or socket operation was used by
that mode. See `webview2-v44b2-native-build.md`. The read-only Smart App
Control registry value was observed as zero; this is not proof that all other
application-control policies are disabled.

`artifacts/AegisBrowser-V44B2-development-20261201r1.zip` is 211,617,657
bytes, SHA-256
`D5FC9251B824DE629C72C3583FD627CF701A4188D6B1E02103CB3E0DCA6BE4AD`.
Manifest SHA-256:
`0196326158C2D3D1E3126B436931E297D2269082EB627E8906D44EEC5B41A3A3`.
Independent verification matched all 330 payload sizes and hashes in both ZIP
and extracted directory, and 121 source identities. It checked unsafe,
duplicate and reparse paths. Integrity is not publisher authentication.
Application DLL SHA-256:
`EA674A50E1EEF3377C423507E45856E7F0C860F707BF7C063855529407FC493D`.
Core DLL SHA-256:
`437B9402A62EE8E735E22EE201DD68237BFEA5F97322D275BFB20B4A2C4C8053`.

The actual packaged application was exercised with fresh synthetic profiles:

* Authenticated SOCKS5 Test, Apply, a response marker correlated through the
  loopback upstream and destination, Disconnect and process exit zero passed.
  `artifacts/v44b2-final-socks-20261201.log` SHA-256
  `9D2C99D3079199878B634DFA4BB3B43DC395E4E50D0E9BCAFAB785251A9C7837`.
* Invalid synthetic SOCKS5 credentials were rejected during Test and Apply;
  no destination receipt or synthetic document was observed over a two-second
  window, and the process exited zero. This is not proof that all network
  routes were blocked. `artifacts/v44b2-final-socks-invalid-20261201.log`
  SHA-256 `3B3408B200F84AC011E1137B2179B72E47AD31EB18B35DFDC3EBE9EF7F8DD676`.
* The gateway reached an authenticated HTTP upstream over IPv6 `::1`, with an
  IPv4 loopback destination and a correlated displayed response; Disconnect
  and process exit zero were observed. This does not test an IPv6 destination
  or browser-to-gateway IPv6. `artifacts/v44b2-final-ipv6-20261201.log`
  SHA-256 `DD6D4203244E32A888F3D4E49699D3F574A90DC4AA23B5ABFA1740646EEA19C4`.

The packaged synthetic gateway worker also passed nine authenticated-IPC unit
and nine local runtime checks. `artifacts/v44b2-auth-ipc-packaged-20261201.log`
SHA-256 `0571DA0DB71B0079F30A1C69EAAC63EC4389A1F335240E9200ADF98A940F4CC8`.
The worker's IPC assumes trusted bootstrap inheritance and caller-verified
executable identity; it does not establish same-user adversary isolation or
protect real proxy credentials. See the packaged gateway README. It is not
launched by the application for protected profiles.

Offline checks passed: 337 transferred, 49 lifecycle, 49 V4.1 integration,
241 proxy state, 62 loopback gateway, 11 health, 14 monitor, 18 credential
binding, 17 synthetic proxy settings, 15 reservation, 34 evidence evaluator,
33 scenario, 29 storage helper, 66 enforcement model, 14 native adapter,
43 journal, 26 simulated recovery, 10 boundary and 11 gateway protocol checks.
The SOCKS fixture self-test passed four checks and the untrusted HTTPS upstream
suite passed eight. Storage-probe mock bookkeeping passed. Symbolic-link
creation was NOT_RUN due to unavailable privilege. The permitted Profile A
governance self-test passed 21 checks; Profile B core-suite remains blocked
because its trusted authorization verifier is not configured.

The journal and recovery backend are simulated integration only. A separately
protected durable anchor and key, race-resistant storage, a privileged owner,
verified process/filter identity, gateway permits and arbitration, and real
recovery after service/BFE/OS failure remain unimplemented. The native WFP
adapter deliberately refuses activation. Browser traffic still uses the
in-process experimental gateway; IPC tests do not establish protected routing.
Do not infer native quiescence, complete DNS/UDP/QUIC/WebRTC containment,
trusted-HTTPS upstream acceptance or service-worker storage qualification.
