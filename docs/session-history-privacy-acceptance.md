# Session history privacy scan handoff

**NOT_RUN:** extended scan against the planned guest. **BLOCKED:** the purely
synthetic scanner checks on this preparation host because its PowerShell script
execution policy rejected the test. No execution-policy change or bypass was
made. The new scanner and its test are uncommitted worktree preparation, not
part of PR #89's existing CI evidence.

Once the disposable guest, test-owned temporary directories and native fixture
execution are separately authorized, and only when script execution is already
permitted by that guest's policy, first run the scanner's synthetic checks from
the checkout root:

```powershell
powershell.exe -NoProfile -File tests/acceptance/session-history-privacy-scan-tests.ps1
```

Record the exit code and count. A missing PASS line or nonzero exit is a failure;
do not proceed as though the scanner were qualified. To run the browser-based
fixture after that, use the built, pinned native fixture and a fresh test-owned
guest TEMP/TMP location (the script restores the inherited environment values):

```powershell
.\tests\acceptance\session-history-privacy.ps1 -BrowserTestsExe .\AegisBrowser.BrowserTests\bin\Release\net10.0-windows\win-x64\AegisBrowser.BrowserTests.exe
```

These commands are source-reviewed, not guest-executed. The second command starts
CEF and loopback networking. If policy blocks either script, record BLOCKED; do
not change or bypass the policy. Capture exit codes and sanitized test output.

The fixture makes a fresh synthetic marker and unique profile and temp folders;
the scanner only walks the sentinel-marked fixture root. It rejects reparse
entries and reports unreadable files, more than 20,000 items, files over 128 MiB
or aggregate content over 1 GiB as INCOMPLETE. It examines the raw canary in
UTF-8, UTF-16LE and UTF-16BE, plus fully percent-encoded, JSON Unicode-escaped,
and base64 variants. It does not cover all encodings, partial encodings,
compressed or encrypted data, filenames as content, or every possible storage
representation. Treat no match as a bounded observation only.

The path-based labels are **tentative attribution**: application-managed
history, browser-engine-managed storage, diagnostic or crash artifacts, or
unclassified traces. Verify ownership independently before changing a finding's
classification. The prior narrow Chromium allowlist is unchanged for acceptance;
other matches still fail the fixture pending investigation. Fixture stdout and
stderr are checked before output is printed. No marker-bearing content is
intentionally emitted. Do not upload raw personal data or scan existing personal
browser profiles.

The fixture scans only files actually present under its newly generated root,
including any fixture-owned profile/cache/temp/log/crash files there. It does
not automatically inspect Windows-wide crash-report directories, import external
crash artifacts, or retain the in-memory marker for a later rescan. Therefore
external dumps and diagnostics are **NOT_RUN**, even on a green fixture. The
next discriminating step is an independently reviewed collection mechanism
that ties only this run's test-owned crash artifacts to its same synthetic
marker, followed by an authorized guest run. Do not scan a personal account's
shared dump directory, make machine-wide crash configuration changes, or delete
Chromium-managed files.

This scan observes local persistence only. It neither observes nor rules out
network transmission; that needs a separately authorized independent network
observer. Session history is not private browsing. It does not clear Chromium
cache or cookies, or hide activity from websites, the network, or the operating
system. Chromium's own local files may retain browsing markers even though the
session-history feature stores its entries in memory.
