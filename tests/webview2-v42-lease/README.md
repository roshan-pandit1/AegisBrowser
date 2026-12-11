# Same-profile lease functional fixture

This test starts two instances of the explicitly selected WebView2 qualification
shell with one newly generated, test-owned profile ID. It does not use an ordinary
browser profile. It verifies the first instance's lock is held, observes the
second process's startup error without printing the profile path, closes that
dialog normally, verifies the first is still ready, and closes the first normally.
It records both application exit codes and tests exclusive lock availability
after the first exits. No process is killed and no profile directory is removed.

From the repository root, after authorized GUI execution and with the pinned SDK
and dependencies already present:

```powershell
dotnet restore tests/webview2-v42-lease/LeaseAcceptance.csproj --source C:\Users\rosha\AegisBrowser\tests\webview2-v42-lease
dotnet build tests/webview2-v42-lease/LeaseAcceptance.csproj -c Release --no-restore
.\tests\webview2-v42-lease\bin\Release\net10.0-windows\LeaseAcceptance.exe C:\Users\rosha\AegisBrowser\AegisBrowser\bin\Release\net10.0-windows\win-x64\AegisBrowser.exe <64-character-executable-sha256>
```

The executable hash alone does not identify its managed assemblies; record their
hashes separately. The restore source shown is local and installs no packages.
The harness deliberately treats an unrecognized localized error, UI Automation
timeout, or unreadable lock as INCONCLUSIVE. It retains process identities on
failure, rather than forcibly terminating a test process. Its observations do not
establish a filesystem security boundary or WebView2 process-tree quiescence.
