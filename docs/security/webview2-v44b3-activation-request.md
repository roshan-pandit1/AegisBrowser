# Proposed V4.4B.3 deny-only experiment — not actionable

No WFP activation is authorized by this document. The compiled controller has
no installation or rollback command, and a verified, integrated suspended
fixture launcher and trusted ownership/cleanup boundary do not exist. **Do not run
the experiment or approve activation on this basis.** This record fixes the
proposed scope and identifies what must be added before an operator can review
an executable request.

The observed development host identifies as Lenovo model `20MAS21902` with a
hypervisor present. That does not establish a disposable VM or isolated
network. Use a separately authorized disposable native-x64 VM with out-of-band
console, known rollback and a second recovery operator. Do not apply this plan
to the normal Windows user, a shared WebView2 executable, or all machine traffic.

## Identified artifacts and scope

* Controller: `artifacts/v44b3-native-controller-20261202-r3/WfpV44b3Controller.exe`,
  SHA-256 `713319D77B07D920B346ED8457FBC4A76912C7CA2B9BD18BBD4BB37D5E55F327`.
* Receiver/probe fixture: `artifacts/v44b3-fixture-20261202-r3/WfpV44b3Fixture.exe`,
  SHA-256 `1379B568523EA27F836CE8C9BDACFEC3277F793D45A19C5B2BD651A67BD750A5`.
* Non-activating launcher check: `artifacts/v44b3-launcher-check-20261202-r3/WfpV44b3LauncherCheck.exe`,
  SHA-256 `09C8F41D5A39D4E66F6060FC3F44D4CADDDD46EB25A518E6AFB188CCE9080887`.
  It tests inputs only and exposes no fixture launch or resume command.
* Proposed scoped AppContainer name:
  `AegisV44B3.Test.ac0971a243c94870b6caed9a84bcca56`; derived SID:
  `S-1-15-2-3836372719-3576064815-3769352614-1239168640-3392673048-1510698627-1281591310`.
* Proposed independent control name:
  `AegisV44B3.Control.ac0971a243c94870b6caed9a84bcca56`; derived SID:
  `S-1-15-2-3064994356-1637436606-4133341021-2682934354-1892289288-2233306231-2389217173`.
* Provider `{d5cf9be0-0bc8-43bd-aa8b-e53814be2aa0}` and sublayer
  `{188b719b-5710-49ec-89ff-02195df234f7}`.
* Four persistent BLOCK filters match only the scoped package SID and protocol;
  their remote address and port are **unrestricted**. They deny the stated
  protocol to every destination for any process with that SID, including the
  following fixtures. They do not authorize proxy routing.

| Layer | Protocol | Filter key | Controlled receiver |
| --- | --- | --- | --- |
| `ALE_AUTH_CONNECT_V4` | TCP | `{4b09455d-0000-43ad-af40-5d6b4442eaa4}` | `127.0.0.1:49751` |
| `ALE_AUTH_CONNECT_V6` | TCP | `{536fc2cf-0a27-48a4-8c95-8d9238ccd78b}` | `[::1]:49752` |
| `ALE_AUTH_CONNECT_V4` | UDP | `{8e5389bf-93d2-4e45-90f8-47285b5d666b}` | `127.0.0.1:49753` |
| `ALE_AUTH_CONNECT_V6` | UDP | `{9e876677-f054-42e0-8b2a-45ede68847eb}` | `[::1]:49754` |

Derivation does not create the identities or establish that they are unused.
Port availability, SID uniqueness, binary integrity and a trusted ownership
ledger must be verified in the eventual disposable environment. Administrative
rights and appropriate BFE access are required for WFP mutation; neither is
granted by the proposal.

The currently executable non-mutating checks are `--plan`, `--self-test` and
`--inspect` on the controller, and `--plan`, `--identity-plan` and `--self-test`
on the fixture. `--inspect` was INCONCLUSIVE on the development host because
its read-only transaction returned access denied. The fixture argument vectors
for a future launcher are documented in `webview2-v44b3-native-fixture.md`;
they are not installation or rollback commands.

The eventual evidence must independently observe all four baseline positive
receipts before installation, scoped attempts during policy, unaffected control
identity traffic, verified owned-object readback and restoration after cleanup.
Absence at a receiver, local send success/failure or matching object fields
alone is not proof of a WFP decision. AppContainer loopback restrictions can
make baseline controls fail without any new WFP policy; if so, stop rather than
change loopback exemptions or host security.

**Installation command: NOT IMPLEMENTED. Verification-after-install command:
NOT IMPLEMENTED. Rollback command: NOT IMPLEMENTED.** A signaled child and an
empty job alone do not establish their relationship or completeness of the
SID's process set. If controller, BFE, operating system or a transaction fails,
retain the exact ledger and scoped objects, stop the experiment and use an
independently authorized recovery owner; never delete unknown WFP objects.
Before requesting activation, implement and review process-bound authenticated
ownership, fresh identity creation, exact-key transactional install/readback,
an independently verified retained child/job association, trusted durable
recovery and exact scoped cleanup. Specify the final controller/fixture hashes,
VM identity and complete commands to the operator for separate approval.
