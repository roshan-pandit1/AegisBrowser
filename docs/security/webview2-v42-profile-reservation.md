# V4.2 qualification profile reservation

The qualification shell maps each nonempty synthetic GUID to a canonical child
of its dedicated profile root. It holds an exclusive existing `.profile.lock`
and a second exclusive `.qualification-reservation.lock` opened without
following a leaf reparse point. Directory ancestors, the root and the profile
folder are opened with reparse-point inspection and without delete sharing;
these handles remain open throughout the reservation. Existing data and lock
files are never deleted by this mechanism. Before use, a bounded scan also
rejects existing reparse points within the synthetic user-data tree; an
inaccessible, overly deep or overly large tree fails closed. That scan does
not pin each child or prevent a later replacement.

The form releases the reservation only after managed controls close. A drain
timeout or uncompleted host disposal leaves the form and reservation open. If
the existing profile lease reports a disposal failure, the independent lock and
directory handles remain held until process exit; a repeated release reports
failure rather than silently releasing them. If closing the independent lock
itself fails, its state cannot be guaranteed. Process termination always ends
process-owned handles and is not successful shutdown evidence.

The directory handles reduce opportunities to rename or replace path components,
but opening a path remains string-based rather than a handle-relative atomic
walk. A same-user or privileged process may still affect filesystem state;
volume identity, aliases, non-NTFS behavior, reparse changes and adversarial
check-to-use races are not qualified. The locks are not an OS isolation
boundary. Windows sharing rules may also prevent other processes from renaming
or deleting held ancestor directories while the candidate runs. Whether every
installed WebView2 Runtime tolerates these held handles is untested; errors must
remain explicit and fail closed.

Offline Windows tests cover canonical duplicate refusal, independent profile
reservations, concurrent contention, a non-destructive delete-access sharing
test with a positive control, reopening, and injected lease-disposal failure
with an independent lock retained. Creating a test-owned symbolic link was
denied on this machine, so the reparse-point rejection execution is NOT_RUN;
no privilege or security policy was changed. No actual WebView2 profile was
opened in this phase.
