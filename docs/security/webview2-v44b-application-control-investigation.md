# Application Control investigation — 2026-12-01

## Evidence

The previous blocker record remains `webview2-v44a3-socks-test-blocker.md`.
The relevant `Microsoft-Windows-CodeIntegrity/Operational` records were read
without executing the helper, updating policies, or modifying security settings.
At 2026-12-01 06:48:28 +05:30, records 354, 355, 356, 357 and 358 shared
activity ID `{9fbc4f31-7fd8-0002-58f1-cf9fd87fdd01}`. In particular:

* Event **3077**, record 356, names `dotnet.exe` as the requesting process and
  `tests/proxy-gateway-loopback/bin/Release/net10.0-windows/ProxyGatewayLoopback.exe`
  as the file blocked. It identifies policy `VerifiedAndReputableDesktop`,
  policy version/id `27555.1000.240208`, GUID
  `{0283ac0f-fff1-49ae-ada1-8a933130cad6}`, and status `0xc0e90002`. Its
  SHA-256 **flat file hash** is
  `326A48AD18C03A9D5A39C1C4AC159BA6DD6F079D738DA0E8E555CF986C8E5F06`.
  The event's separate Code Integrity SHA-256 hash is
  `AB8D53EC1F92129EAC2FA84E1D004CAAD5426C6E09763CA5C78DEE70D187463E`;
  it is not the whole-file hash and must not be substituted for it.
* Event **3033**, record 354, states the file did not meet the requested
  Enterprise signing level. Correlated **3089** signature records report
  `TotalSignatureCount=0`. On 2026-12-01 the current helper's whole-file
  SHA-256 still matched the event's flat hash and `Get-AuthenticodeSignature`
  reported `NotSigned`.
* Event **3099**, record 349, reports that the named policy was refreshed and
  activated at 06:46:34, before the block. The reviewed AppLocker EXE and DLL
  log did not contain a matching block for this attempt. This does not prove
  the absence of all other controls.

The event data supports a Code Integrity policy rejection and missing embedded
signatures. It does not by itself identify every policy rule, establish the
file's reputation, prove how the policy was deployed, or guarantee that a
signature alone will authorize a rebuilt file. The later managed helper DLL
was rebuilt after this event and has a different recorded identity; the event
hash above identifies the blocked native apphost, not that managed DLL.

`CiTool.exe --list-policies --json` returned `0x80070005` (access denied)
in the restricted process context. No elevation, policy refresh, or modification
was attempted. The event log supplies the policy name and historical activation
evidence but does not constitute a complete current policy inventory.

## Supported remediation and retest

1. Preserve the event records, exact flat file hash, source/build identities,
   and the blocked artifact. Have the authorized Windows policy owner review
   the event and determine the applicable organization's policy and approval
   process. A permitted isolated test environment is another option.
2. If the policy owner authorizes signing, use an existing authorized signing
   pipeline and a certificate and chain accepted by that policy. Verify the
   signature and resulting *new* artifact hash; signing changes the file, and
   signature verification is not proof that policy or runtime qualification
   will pass. Do not add trusted roots or deploy policy changes as part of this
   development work.
3. After the owner confirms that the signed artifact is permitted, run the
   existing synthetic negative self-tests and controlled browser SOCKS5 and
   IPv6 observers with fresh synthetic profiles. Preserve the new artifact
   identity, logs, actual process exits and independent fixture observations.
   The pending tests remain BLOCKED/NOT_RUN until that occurs.

Microsoft documents [event IDs 3077 and 3089 and their correlation](https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/operations/event-id-explanations),
[App Control event investigation](https://learn.microsoft.com/windows/security/application-security/application-control/app-control-for-business/operations/appcontrol-debugging-and-troubleshooting),
and [code-signing guidance](https://learn.microsoft.com/en-us/windows/apps/develop/smart-app-control/code-signing-for-smart-app-control).
These procedures require authorization from the policy and signing owners;
they are not instructions to disable or evade the current control.
