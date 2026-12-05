# V4.4B.3 native scope and recovery review

This review is source-level only. No WFP object was installed or removed and
no active receiver or probe was launched. The development controller does not
expose a native mutation command, and protected-profile startup stays blocked.

`DenyOnlyPolicy::DeleteAfterFixtureExit` requires a signaled child handle, an
empty job, and readback of the selected WFP object fields before deleting the
preselected keys. It does **not** prove that the supplied child was assigned to
that exact job, that every process using the relevant AppContainer SID belongs
to the job, or that the independently trusted controller owns the objects.
An unrelated signaled child and empty job are not acceptable recovery proof.
The code cannot yet support an authorized browser or fixture rollback without a
trusted launch ledger, verified retained child/job association, process-scope
closure, independent key and ownership verification, and a separately approved
cleanup procedure. An unknown state must remain blocked; do not delete other
providers, sublayers or filters.

The controller's read-only inspection checks selected object fields in a
read-only transaction. The expected runtime ID in its field comparison comes
from the returned object itself; it is not an independently retained or
authenticated ID. A matching result is neither proof of filter ownership nor
evidence that WFP classified any packet. The updated r3 fixture similarly uses
a bounded read-only transaction for selected-field lookups before its guarded
`during` probe. Transaction, commit or engine-close failure blocks that probe.
No probe was run; AppContainer loopback restrictions may prevent baseline
positive controls even in an otherwise suitable isolated environment.

`EnforcementJournalPathGuard` retains opened ancestor and leaf handles and the
guarded journal uses the same exclusive leaf stream until disposal. It rejects
reparse handles and a multi-link leaf and checks resolved paths. This is path
strengthening, not an independently protected ownership store: no service-owned
ACL, protected authentication key, independent durable anchor, or privileged
controller is established. Same-user/privileged interference and unresolved
filesystem races therefore prevent using the journal as sole authority for WFP
installation or cleanup. The simulation backend does not turn caller-supplied
process or filter observations into verified OS evidence.
