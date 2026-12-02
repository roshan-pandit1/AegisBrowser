# Experimental MainForm UI Automation fixture

This is a separate functional fixture. It launches only the supplied,
hash-checked `AegisBrowser.exe` in `--engine=webview2-main` mode with a new
synthetic profile. It never makes network requests, changes certificate trust,
kills a process or removes a profile. On incomplete observation it retains the
process/profile for investigation. UI Automation Invoke is not keyboard
shortcut verification. Rejected-address UI evidence is not an independent
network or no-dispatch observation.

After local build, with separate GUI execution permission where required:

```
RuntimeAcceptance.exe <absolute-AegisBrowser.exe> <expected-exe-SHA256>
```

The fixture prints app and core DLL hashes as well as the apphost hash. Those
values must be compared with the intended build: the apphost hash alone does
not bind the managed assemblies. It uses bounded UI Automation observations,
and a PID-verified native tab-count query. No sleeps or forced termination are
used. A passing local fixture is not proxy, privacy or sandbox qualification.
