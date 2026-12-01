# Two-profile loopback acceptance

This optional, development-only observer launches two copies of the packaged
MainForm with distinct fresh synthetic profile GUIDs and separate unauthenticated
HTTP loopback proxies and origins. It observes startup health requests, direct
origin canaries, then a browser-triggered request from each application while
checking that the other proxy and origin did not receive it. Each synthetic
origin response carries a fresh random page-title marker. A successful route
observation requires the same new marker in the application's accessible UI
and matching proxy-to-origin source ports; a coincident periodic health request
alone cannot satisfy this observation. The marker is a correlation aid and
does not authenticate browser ownership. A coincident request on the other
route makes the result inconclusive. It observes normal process exit and
profile locks after successful tests. OS process teardown can itself release
locks. This checks selected traffic only; it does not prove process separation,
credential isolation, DNS/UDP containment or OS security isolation.

Build offline using `dotnet build tests/proxy-two-profile/ProxyTwoProfile.csproj
-c Release` with NuGet.Config's empty source list. Execute only an independently
verified packaged candidate using the absolute executable path as the sole
argument. An individual UI Automation operation has a five-second deadline;
an uncertain operation, missing evidence, interruption or timeout is
inconclusive. On failure no window close or process termination is attempted;
observer-owned local fixtures stop as the observer exits. Preserve the printed
PIDs, GUIDs and output. Synthetic profile directories are not deleted.
