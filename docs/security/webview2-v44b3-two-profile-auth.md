# V4.4B.3 authenticated two-profile functional observation

On 2026-12-02 the actual packaged V4.4B.2 application was run on the authorized
development machine with two new synthetic profile GUIDs. No WFP filters,
firewall rules, certificate trust or Windows security settings were changed.
This is functional proxy evidence, not OS isolation or release qualification.

The selected candidate archive SHA-256 was
`D5FC9251B824DE629C72C3583FD627CF701A4188D6B1E02103CB3E0DCA6BE4AD` and
its extracted manifest SHA-256 was
`0196326158C2D3D1E3126B436931E297D2269082EB627E8906D44EEC5B41A3A3`.
Immediately before the run, the extracted application DLL and core DLL
matched their recorded hashes
`EA674A50E1EEF3377C423507E45856E7F0C860F707BF7C063855529407FC493D` and
`437B9402A62EE8E735E22EE201DD68237BFEA5F97322D275BFB20B4A2C4C8053`.
The complete candidate payload had previously been independently verified as
documented in `webview2-v44b2-candidate-20261201.md`; this immediate check
did not repeat all payload hashes and is not publisher authentication.

The observer was built using the empty NuGet source configuration and run with
process-scoped .NET telemetry, certificate generation and tool-path controls.
The exact observer command was:

```powershell
.\tests\proxy-two-profile-auth\bin\Release\net10.0-windows\ProxyTwoProfileAuth.exe C:\Users\rosha\AegisBrowser\artifacts\webview2-v44b2-development-20261201r1\app\AegisBrowser.exe
```

The observer created two test-owned loopback proxies and two independent
loopback origins. It generated distinct synthetic credentials in memory,
configured the two actual MainForm proxy-settings dialogs, and did not place
credentials in command-line arguments or deliberately print them. Direct
origin canaries, each proxy's correct-credential positive control, and each
proxy's rejection of the other fixture credential passed. Both profiles'
Test and Apply operations were observed at their respective proxy and origin.
Each application displayed a fresh response marker correlated through its own
authenticated upstream's outbound source port to its origin. No additional
occurrence of the other profile's synthetic credential was observed at either
test-owned upstream during this bounded run.

Both application processes and the observer exited with code zero. Application
PIDs 11212 and 3756 and their fresh profile GUIDs are recorded in the log as
historical observations. Both profile lock files were available after process
exit; Windows process teardown can itself release handles, so this is not
independent proof of deliberate lease release before exit. The observer
requested normal close only after all checks passed and did not forcibly
terminate either application. Its failure path requests no further close or
termination and preserves the synthetic profiles.

The observation does not prove general cross-profile credential isolation,
absence of other traffic or credential leaks, authenticated browser process
ownership, DNS/UDP/QUIC/WebRTC containment, or security of a real proxy.
Fixture markers and socket ports are correlations, not authentication of the
browser's operation or process identity. No runtime result is transferred to
the later V4.4B.3 source or a later candidate without separately identified
evidence.

| Artifact | SHA-256 |
| --- | --- |
| `artifacts/v44b3-two-profile-auth-20261202-attempt1.log` | `7C7278D58356C4C4C542C764F32855D02090430696DD81DD1AB2F9AA553AE9D8` |
| `tests/proxy-two-profile-auth/Program.cs` | `817372CF20095992CEC3F55DFE84F8DAB1DBAF37F5925559BC7F14F5F6FD7D57` |
| Observer executable | `0808774177EED8660C73861DF5C99B7CF228BE8796D1B30A2DEACC4081445F6C` |
| Observer managed DLL | `84AD2F4B258D050306613FB92B1547A83C55DE4BC99066BA760E991DA8CA80FF` |
