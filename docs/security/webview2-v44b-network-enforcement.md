# V4.4B network enforcement development

Status: development only. No WFP filters are activated by this work. Protected
proxy profiles remain blocked before browser initialization; Release A and
Release B remain NO_GO. The application navigation gate, a responding proxy,
and a simulated backend do not establish an OS-enforced kill switch.

## Existing infrastructure and boundary

`ProxyRepository.EnsureRuntimeReady` rejects required or interrupted proxy
configuration under a matching `ProfileLease` before CEF initialization.
WebView2 qualification uses a separate synthetic profile reservation; it does
not authorize protected profiles. `LoopbackProxyGateway` currently runs inside
the application process. The process that would need to contact the upstream
is therefore not reliably separable from the host's other traffic by an ALE
application-path rule. V4.4B.2 adds a separate synthetic gateway prototype
with mutually authenticated IPC, but the application does not launch it for
protected profiles and its process, executable and security boundary are not
independently qualified. WebView2 Runtime executables can be shared with unrelated
applications, and observing a PID or an executable path after startup does not
close child-creation races. A future independently identified gateway process
and an independently verified, pre-network browser process boundary are
prerequisites, not features supplied by this candidate. A same-user process
may access an unprotected loopback listener; it is not authenticated merely by
its source address or a request marker.

The existing test-only WFP infrastructure is under `tests/containment`.
`WfpPrivateTestBlock.cpp` uses a dynamic test session; its objects vanish with
the session. `WfpSupervisorPolicy.hpp` and `WfpProcessSupervisor.cpp` implement
separately guarded, persistent, narrowly scoped synthetic AppContainer testing
with transactions, readback and job/child-gated cleanup. The observer and
contained launcher are research tools, not browser process attribution or
release evidence. Existing tests require their explicit authorization and
disposable environment guards. No new permission to run them is implied here.

Microsoft documents that WFP ALE AUTH_CONNECT layers authorize outbound TCP
connections and the first UDP packet to a remote tuple, and that available
conditions include application, package, address, port and protocol. ALE app
identity is a normalized path; it is not a per-instance durable browser
identity. IPv4-mapped IPv6 and other layers require explicit consideration.
[ALE layers](https://learn.microsoft.com/en-us/windows/win32/fwp/ale-layers),
[available conditions](https://learn.microsoft.com/en-us/windows/win32/fwp/filtering-conditions-available-at-each-filtering-layer),
[ALE identity](https://learn.microsoft.com/en-us/windows/win32/fwp/application-layer-enforcement--ale-).
WebView2 uses a changing group of processes tied to a browser process and user
data folder, and applications can share a user data folder; this is not proof
that a particular WFP condition contains the entire group. [WebView2 process
model](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-model).

WFP dynamic session objects are deleted when the session ends, including a
controller crash; they do not alone preserve a fail-closed boundary. Persistent
objects require exact ownership, independent readback and narrowly authorized
recovery; persistence alone does not prove BFE/OS-restart continuity. WFP
policy changes can cause flow reauthorization, but an existing flow and its
timing must be tested rather than assumed closed. [FwpmEngineOpen0](https://learn.microsoft.com/en-us/windows/win32/api/fwpmu/nf-fwpmu-fwpmengineopen0),
[ALE reauthorization](https://learn.microsoft.com/en-us/windows/win32/fwp/ale-re-authorization).

## Requirements still needing a real boundary

The eventual enforceable policy must identify the profile, session, independently
retained process identity and lifetime, route generation, gateway/upstream
endpoints, address family, transport, filter ownership and verified state.
Never use PID or shared executable path alone to authorize a session. Deny
unknown routes for required-proxy sessions before any browser network activity;
retain restrictions during switching, gateway failure and incomplete shutdown.
The policy model and mock tests are simulations, not proof that WFP implements
these conditions or that the current process topology is enforceable.
Backend callbacks in the development coordinator are synchronous and run under
its state lock. A stalled backend can therefore delay failure and shutdown
events; bounded, independently supervised backend execution remains necessary
before it can serve as an enforcement liveness boundary.
The coordinator's used-generation set is in memory only. It does not reject a
stale authorization across a process or operating-system restart; a durable,
authenticated recovery ledger and independent process identity are still
required.

DNS and resolver-service traffic, DNS-over-HTTPS, IPv4/IPv6 and mapped
addresses, TCP/UDP, QUIC/HTTP3, WebRTC/STUN, service workers, subresources,
redirects, background services and external protocol handlers need independent
end-to-end qualification. Browser flags and intercepted requests cannot prove
absence of other paths. Browser, renderer, network-service, gateway, broker,
BFE and OS failures, unexpected children and PID reuse require observation and
failure testing in a separately authorized disposable environment. Unknown
policy ownership or uncertain process exit must retain the reservation and
restrictions; never delete unrelated WFP or firewall objects.

## Draft for separate activation authorization

No real activation is requested or authorized by this document. Before any
request is actionable, the operator must fill in and independently verify a
disposable native-x64 VM identity, rollback access and snapshot; an exact signed
test executable path and SHA-256; a freshly created synthetic AppContainer SID
and retained job/process handles; exact provider, sublayer and filter GUIDs;
and the exact preallocated controlled loopback endpoints and ports. The
requested scope must identify whether it tests IPv4 or IPv6 and TCP or UDP,
and must not select a shared WebView2 image path or the normal browser/user
token. Specify the executable, SID, address, port and protocol for every rule
and positive control before approval. Existing WFP and firewall state must be
inventoried read-only before and after.

Proposed operator question after those values are fixed: “May the isolated
test controller install the listed test-owned WFP rules solely for the listed
synthetic AppContainer and controlled endpoints in this disposable VM, run the
specified positive and negative controls, and remove only those exact verified
objects after the retained child and job are confirmed stopped?” The effects
include denied test traffic and, if scope or rollback is wrong, possible loss
of VM or host connectivity. Keep an out-of-band console and a second recovery
operator available. If object identity, child exit, BFE state, readback or
cleanup is uncertain, stop, retain the ownership ledger and preserve or discard
the disposable VM under its separately authorized procedure; do not delete
unknown filters or “fix” connectivity by weakening host policy.
