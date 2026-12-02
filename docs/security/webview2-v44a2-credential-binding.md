# Synthetic proxy credential binding

The experimental proxy editor stores configuration through `ProxyRepository`
and `ProxyConfigurationService`. Credentials are separate from the saved
settings: they are stored using `ProxyCredentialVault` with Windows DPAPI
`CurrentUser` protection and are referenced by an opaque credential ID. The
vault binds encryption entropy to the profile ID and credential ID. The save
service requires replacement credentials if the protocol, host, port or
credential reference changes. When replacing or removing a credential, the
service commits the new proxy revision before attempting to delete the prior
encrypted file; it reports a warning if deletion fails. If a commit outcome is
uncertain, it deliberately retains a newly encrypted file rather than risking
deletion of a referenced credential.

`SyntheticProxyCredentialBinding.Create` calls the synthetic settings owner's
existing `ReadCredentials` method. That method requires the active browser and
settings profile leases and checks the currently saved profile, proxy identity,
revision, endpoint and credential reference before decrypting. The helper turns
the resulting managed strings into temporary UTF-8 arrays, constructs a
`ProxyBoundCredentials` object bound to that saved revision and endpoint, then
zeros the temporary arrays. Dispose the returned binding after passing it to
`LoopbackProxyGateway.StartBound`; the gateway owns a separate copy until its
own shutdown. No credential is placed in command-line arguments or deliberately
written to diagnostics.

The binding is a point-in-time check, not a revocation channel. Callers must
stop the gateway when its configuration changes or the synthetic profile lease
is lost, and must guard against concurrent changes between validation and use.
Disposing the binding does not clear a copy already owned by a gateway. DPAPI
does not protect secrets from an attacker or another process running as the same
Windows user. Immutable managed credential strings may remain in memory until
garbage collection; zeroing transient byte arrays does not erase those strings
or establish that secrets are absent from process memory or crash dumps. The
managed API does not authorize access to production protected profiles or prove
network containment.

The separate `tests/synthetic-proxy-credentials` test uses random synthetic
credentials, profile-local temporary files and a loopback gateway. Its 18
checks cover ciphertext checks, cross-profile and stale/mismatched revision,
endpoint and credential reference rejection, credential replacement and
removal, and binding a loopback gateway. The initial sandboxed run could not
access Windows DPAPI (`0x80131501`); the authorized run outside the sandbox
passed. The retained synthetic fixture directory is under `artifacts`; no
existing browser profiles or user credentials were accessed. These tests do
not establish end-to-end browser routing, same-user secrecy or containment.
