# V4.4B.3 fixed-scope native controller

This is a compiled **research** controller, not an operational protected-browser
enforcement service. Its default mode is the non-activating plan. The only
other accepted modes are `--self-test` and read-only `--inspect`. An activation
or cleanup command is rejected before opening WFP. No identity was created,
no filter was added or removed, and no firewall/security setting was changed.
Protected-proxy profiles remain blocked; Release A and Release B remain NO_GO.

## Fixed proposed test scope

The non-mutating plan derives this AppContainer SID from its fixed name; the
derivation does not create the identity or prove it is fresh or unused:

* Name: `AegisV44B3.Test.ac0971a243c94870b6caed9a84bcca56`.
* SID: `S-1-15-2-3836372719-3576064815-3769352614-1239168640-3392673048-1510698627-1281591310`.
* Provider: `{d5cf9be0-0bc8-43bd-aa8b-e53814be2aa0}`.
* Sublayer: `{188b719b-5710-49ec-89ff-02195df234f7}`.
* IPv4 TCP filter: `{4b09455d-0000-43ad-af40-5d6b4442eaa4}`.
* IPv4 UDP filter: `{8e5389bf-93d2-4e45-90f8-47285b5d666b}`.
* IPv6 TCP filter: `{536fc2cf-0a27-48a4-8c95-8d9238ccd78b}`.
* IPv6 UDP filter: `{9e876677-f054-42e0-8b2a-45ede68847eb}`.

The proposed conditions are `ALE_PACKAGE_ID` equal to that SID and
`IP_PROTOCOL` equal to the corresponding TCP or UDP value, with persistent
BLOCK action at `ALE_AUTH_CONNECT_V4` or `ALE_AUTH_CONNECT_V6`. There is no
remote-address or port restriction: these blocks would affect **all** TCP/UDP
destinations for any process with that SID, including loopback. No permit rule
or claim about other protocols, DNS brokers, pre-existing flows, browser
descendants, unrelated applications, arbitration or OS restart follows.

## Compiled code and non-activating checks

Source: `tests/containment/WfpV44b3Controller.cpp`, SHA-256
`0361CEE0F0EA9A8A1EB41D1C5E3EDD22E373A5C2E9DA252209103E813A13FC26`.
Compiled x64 binary:
`artifacts/v44b3-native-controller-20261202-r3/WfpV44b3Controller.exe`,
SHA-256 `713319D77B07D920B346ED8457FBC4A76912C7CA2B9BD18BBD4BB37D5E55F327`.
It was built using MSVC 19.52.37029 x64 and Windows SDK 10.0.26100.0 with
`/std:c++17 /EHsc /W4`; compilation and link produced no warnings or errors.
Typed wrappers retain the existing native `DenyOnlyPolicy` transactional
install, selected-field verification and fixture-job-gated removal methods in
the executable. Object-symbol inspection found all three wrappers; import
inspection found `FwpmFilterAdd0`, `FwpmFilterGetByKey0`,
`FwpmFilterDeleteByKey0` and `FwpmTransactionBegin0`. The PE has no exports,
and no current command path invokes those retained methods. Their existence or
import does not constitute execution or validation of those methods.

From the repository root, the supported commands are:

```powershell
.\artifacts\v44b3-native-controller-20261202-r3\WfpV44b3Controller.exe --plan
.\artifacts\v44b3-native-controller-20261202-r3\WfpV44b3Controller.exe --self-test
.\artifacts\v44b3-native-controller-20261202-r3\WfpV44b3Controller.exe --inspect
```

The plan and in-memory block-shape self-test passed. Inspection uses a bounded
`FWPM_TXN_READ_ONLY` transaction and selected-object lookups; it never changes
policy. Both sandboxed and approved outside-filesystem-sandbox attempts on the
previous equivalent r2 returned `ERROR_ACCESS_DENIED` (5) at transaction begin.
The r3 sandboxed attempt also returned 5. The result is INCONCLUSIVE, not
evidence that filters are present or absent. An earlier r1 nontransactional
sequence reported each fixed key absent; because those lookups were not one
transaction, this is historical observation only, not a consistent snapshot.
The inspection checks only the six listed keys and selected fields; it does not
enumerate all provider objects, prove historical ownership or authorize removal.
Microsoft documents `FWPM_TXN_READ_ONLY` and its required engine access in
[FwpmTransactionBegin0](https://learn.microsoft.com/en-us/windows/win32/api/fwpmu/nf-fwpmu-fwpmtransactionbegin0).

## Why activation and rollback are not yet available

No installation, verification-after-install or rollback command is supplied
because the required security boundary does not exist. The existing suspended
launcher verifies the older single-IPv4 supervisor protocol; it is not wired to
the new four-protocol fixture. A disposable environment, fresh AppContainer
creation with explicit existing-identity refusal, reviewed fixture executable
hash, suspended creation and token verification, retained job/process handles,
independent observations, a durable protected ownership ledger and trusted
operator authorization must be connected before mutation is safe. A separate
administrator-approved recovery owner must verify exact object identity and
process/job termination before deleting only its owned keys. Runtime IDs may
change after BFE or OS restart; no recovery or boot-time continuity is proven.
Do not turn a PID, a name, this document or an environment variable into proof
of authorization. No permit-only proxy routing is implemented.
