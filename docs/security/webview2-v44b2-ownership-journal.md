# V4.4B.2 ownership journal and simulated recovery

`EnforcementOwnershipJournal` records a fixed, versioned, HMAC-authenticated
append-only sequence in an exclusively opened synthetic file. Version 2 binds
the profile, session and proxy generation; owner and browser process claims;
package SID claim; gateway process claim; both gateway and upstream endpoint
claims; and provider, sublayer and four filter keys. Runtime IDs, once supplied,
cannot change. Earlier V1 journal headers are rejected; no automatic migration
or interpretation is performed. These fields are claims and do not validate a
Windows token, PID lifetime, WebView2 process tree or the WFP engine.

An install/removal intent must be recorded before a simulated action, and an
installed/removed record is written only after the corresponding simulated
verification. Writes are serialized, flushed with `Flush(true)`, and any write
failure poisons the open instance. A flush is not independent proof of power-loss
or storage-controller durability. Truncation, malformed records, foreign
identity, incorrect HMAC, an old external anchor and out-of-order phases fail
closed. An independent, protected durable anchor and key are mandatory to
detect replacement or replay of a whole previously valid file. Neither a
production anchor store nor protected key custody is implemented. A crash
between journal flush and independent anchor advancement produces a mismatch
and requires investigation, not a guessed successful rollback.

`JournaledResearchBackend` connects the journal to `NetworkKillSwitch` only
through a sealed in-memory simulated driver. It flushes and asks the caller's
anchor interface to advance before simulated installation/removal, and latches
indeterminate on errors, failed verification, stale anchors or missing process
and ownership observations. It never invokes WFP; its simulated process and
filter observations are not authenticated or independent OS evidence. The
separate recovery assessor never grants permission to remove a real filter.
Protected-browser authorization remains false.

Path reparse-point checks are non-atomic. This code does not install a service,
set directory ACLs, provide race-resistant handle-relative filesystem access,
create a protected directory, or defend against an attacker with the same user
and key. Runtime filter IDs may change after BFE or OS restart; mismatch must
retain restrictions and require independent recovery. Unknown/partial installs,
owner failure and unverified child exit must never trigger removal. A future
privileged supervisor must establish exact process identity and lifecycle,
compare native owned-object readback, protect anchor and key, and provide a
separately authorized cleanup procedure. No real backend is wired to this seam.

Tests under `tests/enforcement-journal` and `tests/journaled-research-backend`
use fresh synthetic data and a purely in-memory driver, anchors and witnesses.
They do not activate filters or establish crash-safe OS enforcement.
