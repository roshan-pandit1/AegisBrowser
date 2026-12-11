# V4.4B.2 native build and managed adapter

On the native x64 development machine, the tool shell did not initially
inherit the developer command-prompt environment. Invoking the installed
`C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat`
in the compiler process initialized the x64 tools. MSVC reported version
19.52.37029 for x64, its linker reported 14.52.37029, and
`WindowsSDKVersion` reported 10.0.26100.0. `vswhere` reported the Build Tools
instance as incomplete despite the successful compile and link below; this
observation does not establish that every optional component is installed.

The following command built a separate artifact without replacing prior
evidence:

```text
cl.exe /nologo /std:c++17 /EHsc /W4 /Fe:artifacts\native-v44b2-review-20261201\WfpProcessSupervisor.exe /Fo:artifacts\native-v44b2-review-20261201\WfpProcessSupervisor.obj tests\containment\WfpProcessSupervisor.cpp
```

The build and link exited zero with no warnings. `dumpbin /headers` reported
PE32+ machine `8664` (x64). Its `--self-test` exited
zero and reported the synthetic policy scope checks passed. The dispatch and
self-test were inspected: this invocation performed no WFP, process or
socket operations. The `--execute` and `--client` activation paths were not
run and their existing authorization guards remain unchanged.

| Input or artifact | SHA-256 |
| --- | --- |
| `WfpProcessSupervisor.cpp` | `78FEF6671DB9E66A66A4FDCF771A74974C5BDB53391CF9C1024821AB39B59F07` |
| `WfpV44bDenyOnlyPolicy.hpp` | `99899420681FC092CF7C623D5F8A2405592DB0C139D0C4B4D5B076D331716BA0` |
| built `WfpProcessSupervisor.exe` | `64069AD8626F1A6670D433D5B30D3ADF67E67BFB2F5BFD2F3E69DEC1989E660E` |

`AegisBrowser.Core/NativeWfpResearchBackend.cs` provides a non-activating
managed interface to the kill-switch coordinator and a projection of four
proposed browser TCP/UDP family blocks. Its process and scope fields are
untrusted claims; it never calls native WFP, supplies a gateway permit,
verifies or removes a filter, or authorizes protected browsing. Its UI-free
source-linked test suite passed 14 checks, including coordinator refusal.
This is an integration seam, not an active native bridge. Native permit and
arbitration design, authenticated process isolation, durable recovery,
independent WFP packet evidence and separately authorized activation remain
required. Neither native compilation nor synthetic shape checks establish a
working OS kill switch.
