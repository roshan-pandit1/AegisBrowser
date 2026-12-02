# V4.4B.3 Windows journal-path hardening

`EnforcementJournalPathGuard` is an opt-in Windows local-drive primitive. It
opens each existing ancestor top-down without delete sharing, opens the leaf
exclusively with `FILE_FLAG_OPEN_REPARSE_POINT` and write-through, checks the
opened handles for reparse attributes and expected types, rejects a leaf with
multiple hard links, and compares each handle's final resolved path with the
requested absolute path. `CreateGuarded` and `OpenGuarded` on the ownership
journal perform all journal I/O through that same held leaf handle and retain
the ancestor handles until disposal. These entry points do not fall back to
the previous non-atomic path-check method. Existing unguarded entry points are
retained for prior synthetic tests and must not be selected for a privileged
controller scope.

This is not a trusted storage boundary. It neither sets nor verifies an
administrator-owned ACL, protects against same-user or privileged attackers,
implements an independent anti-rollback anchor/key, nor proves filesystem
semantics across all volumes, aliases, device paths or case-sensitive
directories. Path comparison is case-insensitive; only ordinary local drive
paths are accepted. The sequence of opens cannot prove who controlled a
directory before it was opened. A future separately authorized controller
must establish trusted storage, independently verified process identity and
filter ownership, and authenticated/authorized requests before mutation.

The path regression suite retains fresh synthetic workspace files and passed
10 checks with directory access outside the filesystem sandbox, including
exclusive-open refusal, the same leaf stream used for journal I/O, reopening
with the exact anchor, and stale-anchor rejection. A sandboxed attempt failed
with access denied before these checks. The existing 43 journal and 26
simulated recovery checks passed; no filters were installed or inspected.
Symbolic-link and hard-link race tests, hostile same-user testing, real
privileged service ACLs and power-loss durability were not run.
