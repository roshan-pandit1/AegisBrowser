# Synthetic separated gateway process

This **development-only**, dormant helper reuses `LoopbackProxyGateway` in a
separate process. The application does not launch it, and it has no protected
profile or WFP integration. The legacy option `--synthetic-loopback` reads a
fixed-size non-secret frame from redirected standard input and returns a port
on redirected standard output. The frame contains synthetic tags and two
distinct loopback ports; it contains no usernames, passwords, credential IDs,
personal profile paths or arbitrary addresses. It supports only an
unauthenticated HTTP upstream and explicitly approved IPv4 loopback
destination. Existing gateway concurrency and timeout limits remain in force.
The unauthenticated sender chooses both ports: the helper cannot verify that
the listeners actually belong to a test fixture, and must only be used when
the operator independently controls those endpoints.

The legacy channel and synthetic tags do **not** authenticate either process.
The separate `--authenticated-loopback` mode receives a per-launch bootstrap
over redirected standard input and uses a single-instance, current-user named
pipe. It verifies the Windows pipe peer PID against a retained process handle
and creation time, and authenticates a mutual HMAC-SHA256 challenge transcript
containing both process instances and fresh challenges. No secret appears in
arguments, environment variables, configuration or logs. An EOF on the
authenticated channel is an incomplete shutdown, not a success. On incomplete
startup or shutdown the supervisor retains the child handle and pipe; callers
must retain the returned exception or supervisor until independently confirmed
child exit. Repeated stop calls share the same task; after a timeout or failure
that task remains unsuccessful and cannot retry shutdown. A crashing supervisor
loses its in-process handles.

This authenticates possession of the bootstrap secret and checks that the pipe
peer matches the expected live process instance. It does **not** authenticate
the executable's contents or publisher: independently verify and authorize the
worker executable before launching it. It also assumes exclusive ownership of
the redirected bootstrap handle; an inherited restricted-handle list has not
been implemented. Same-user processes may be able to inspect memory, duplicate
handles, impersonate peers or use the loopback listener, which has no client
authentication. The caller-selected upstream and destination ports are not
independently proven to belong to test fixtures. The generation and session
tags are synthetic claims, and replay history is not durable across supervisor
restarts. The secret is cleared after authentication, but a process or OS crash
dump taken while the handshake is in progress could contain it; crash-dump
access controls and suppression are not established by this fixture. No
persistent filter, privileged service, child job/suspension
protocol or crash-safe enforcement has been implemented here.
Cancellation deadlines on standard streams and awaited gateway disposal do not
independently prove that shutdown will finish within a bound on Windows.
Do not use this helper with real credentials or protected browsing. No claim is
made that process separation alone prevents direct traffic or leaks.

An independently qualified supervisor, dedicated isolated security identities,
authenticated IPC bootstrap and lifecycle/ownership protocol are required before
this can be connected to any real profile or OS-enforcement backend. Startup,
post-crash recovery and safe cleanup require separate qualification. Building
the helper does not launch it or change Windows security policy.
