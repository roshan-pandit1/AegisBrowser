# V4.4B dormant WFP deny-only research source

`tests/containment/WfpV44bDenyOnlyPolicy.hpp` extends the existing disposable
supervisor research code. It is not wired into the application or any command
line, installs nothing during normal builds or self-tests, and is not a
WebView2 enforcement backend ready for activation. Required-proxy profiles
remain blocked. No filters, service, driver or firewall rules were installed
for this change.

The source expresses persistent, SID-scoped **block-only** TCP and UDP filters
at `ALE_AUTH_CONNECT_V4` and `ALE_AUTH_CONNECT_V6`. Four filter keys, a provider
and a sublayer must all be nonzero and distinct. It reuses the existing
prototype's provider and sublayer exact comparisons and transactional WFP
object construction. Filter readback validates exact key, owner, sublayer,
layer, action, permitted flags, runtime ID, package SID and protocol. A failed
commit is not called successful; if committed objects fail readback, they are
retained rather than deleted by a destructor. The test-fixture teardown requires
a signaled retained child handle, an empty retained job, and exact revalidation
within a transaction before deleting only the owned keys.

This code deliberately supplies **no permit rules** and does not enable proxy
routing: allowing a gateway safely requires a verified independent browser
identity, independently scoped gateway identity, narrowly defined filtering
arbitration and a recovery design. The current in-process gateway shares the
application process; a WebView2 runtime executable or PID is not a unique
session identity. An AppContainer package SID alone is not proof that every
network-capable descendant or broker belongs to a profile, or that no unrelated
process shares that identity. The caller must independently establish scope;
this source does not do so. The fixture job check is not suitable for browser
cleanup without an independently verified complete process boundary.

These filters do not establish coverage for every transport, existing flows,
DNS brokers, background processes, application loopback restrictions, or WFP
arbitration with other providers. Object readback is not a packet decision.
Persistent objects are not a demonstrated reboot or BFE-restart kill switch;
the research provider has no independently qualified privileged owner/service
or boot-time policy. On uncertain verification, identity, child lifetime,
transaction outcome or recovery, leave owned policy in place for an
authorized administrator rather than remove unrelated rules or permit traffic.
Do not activate this code on the development laptop.

Installation and removal commit failures have separate uncertain states;
neither is evidence that the owned objects are absent. This source does not
provide a durable owner-authenticated recovery ledger or provision and verify
object ACLs. Those omissions block activation even in a future test until a
separately reviewed owner and recovery mechanism is available.

`WfpProcessSupervisor.cpp --self-test` includes in-memory checks for the four
filter shapes, incorrect action/runtime ID/flags and duplicate keys; it makes
no WFP policy call, starts no child and opens no socket. Native compilation and
execution are **NOT_RUN** on this host because an MSVC x64 toolchain was not
found. No OS-enforcement claim follows from these source checks. The existing
supervisor's isolated-host opt-in and authorization guards are unchanged.

Microsoft references: [WFP object management](https://learn.microsoft.com/en-us/windows/win32/fwp/object-management),
[filter arbitration](https://learn.microsoft.com/en-us/windows/win32/fwp/filter-arbitration),
[filtering conditions available at each layer](https://learn.microsoft.com/en-us/windows/win32/fwp/filtering-conditions-available-at-each-filtering-layer),
and [WFP access control](https://learn.microsoft.com/en-us/windows/win32/fwp/access-control).
