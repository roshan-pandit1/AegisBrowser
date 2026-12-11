# V4.4B.3 suspended fixture-launch primitive

`tests/containment/WfpV44b3FixtureLaunch.hpp` adds a native, non-activated
fixture-launch primitive. It is not wired to the research controller or
application. No launch, resume, packet or WFP operation was executed.

The primitive accepts only fixed scope/control roles, allowed phases and a
32-character lowercase hexadecimal synthetic marker. It holds the fixture
image and directory handles, rejects reparse paths and hard-linked leaf files,
checks the x64 PE header and the reviewed r3 fixture SHA-256, and derives the
fixed role's AppContainer SID. Its compiled but uninvoked launch method creates
a suspended child and retains its process, thread and single-process job
handles, then uses the existing `VerifySuspended` checks for process creation
time, image path/hash, token AppContainer SID/capability and `IsProcessInJob`
membership. On a partial post-creation failure it retains the process and job
handles and reports an incomplete result; it does not terminate or resume the
child. Its destructor deliberately does not close a live kill-on-close job.
Suspension follows the `CREATE_SUSPENDED` creation flag and this launcher's
absence of a resume call; it is not independently measured after creation.
If the containing object is destroyed while the child is live, leaked handles
are no longer accessible for explicit recovery. Process termination also closes
the job and can kill its child. Neither behavior is crash-safe retention.

The implementation deliberately omits the fixture's active-mode environment
opt-in. Even if incorrectly resumed, this version's fixture should reject its
socket mode. A future authorized launcher must bind any such opt-in to a real
independent operator authorization and independently verified disposable
environment. No trusted authorization mechanism or resume path is provided.

The association observation is made while the launcher retains the original
child and job handles; it does not prove no other process or broker shares the
AppContainer SID, establish trusted service ownership, prevent same-user handle
duplication or establish a protected image-directory ACL. It does not capture
probe output, persist a privileged ownership ledger, authorize filter cleanup,
or resolve shutdown after controller process death. A kill-on-close job would
also close when the owner process exits; retention inside that process is not
crash-safe enforcement. Creation itself is untested and must not be invoked
until separately authorized, independently reviewed and run in a disposable
environment. The scope test and launcher must not be used for actual WebView2.

MSVC 19.52.37029 x64 with SDK 10.0.26100.0 built
`artifacts/v44b3-launcher-check-20261202-r3/WfpV44b3LauncherCheck.exe` with
`/std:c++17 /EHsc /W4`, zero warnings and errors. The following commands do
not start a process or change WFP state:

```powershell
.\artifacts\v44b3-launcher-check-20261202-r3\WfpV44b3LauncherCheck.exe --self-test
.\artifacts\v44b3-launcher-check-20261202-r3\WfpV44b3LauncherCheck.exe --execute
```

`--self-test` passed input validation; `--execute` was refused with exit code
2. No actual `Attempt.Start`, process creation or OS identity check was run.

| File | SHA-256 |
| --- | --- |
| `tests/containment/WfpV44b3FixtureLaunch.hpp` | `FDF38B3238C5F10905EC74C06A24DD6076665B9A3CD673461FA698187AA6FDCB` |
| `tests/containment/WfpV44b3LauncherCheck.cpp` | `F280E71757AB9518E04A79A79AE6BB4B935FBB2BC58E9834F8225CE895814CA3` |
| compiled `WfpV44b3LauncherCheck.exe` | `09C8F41D5A39D4E66F6060FC3F44D4CADDDD46EB25A518E6AFB188CCE9080887` |
