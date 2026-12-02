# Synthetic service-worker probe investigation

The V4.2 packaged runtime tests recorded `ERROR` for the service-worker
positive control in two synthetic profiles and in a fresh InPrivate profile.
The original probe discarded all exception information; those observations
do not establish whether registration, activation, messaging or worker-side
storage failed. The reported nonmatching marker lacks a positive control and
remains **INCONCLUSIVE**. No previous result has been changed.

The qualification host currently registers a two-argument
`AddWebResourceRequestedFilter` and only supplies the synthetic worker script
while a storage operation is in progress. Microsoft documents that the
three-argument overload selects request-source kinds and that service/shared
worker requests can be raised for any appropriately filtered control in the
same profile. The old filter and synthetic worker-script routing are a
plausible area for investigation, but the retained evidence does not prove
which request was raised or why the worker failed. Blindly registering the
same worker filter on multiple controls would introduce additional callback
and lifecycle concerns. See [WebView2 filter API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.addwebresourcerequestedfilter)
and [request source kinds](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2webresourcerequestsourcekinds).

This change adds only fixed, allowlisted worker failure stages to newly
completed synthetic probe reports: registration (1), lookup (2), activation
(3), messaging (4) or worker execution (5). A corresponding bounded
`StorageWorkerFailureStage` journal observation contains the numeric stage
only. The parser rejects arbitrary stage strings and stages for other storage
mechanisms. Exception text, URIs, cookies, marker values, headers and page
content are not recorded. The UI's existing `ERROR` result remains unchanged;
older results with no stage remain accepted. A timed-out operation or a
worker that never returns a result cannot supply a stage and still does not
establish completion.

The offline Node mock tests exercise the five stages and the C# helper tests
enforce the stage whitelist and existing parser/resource policy. They do not
exercise WebView2, prove interception, or qualify service-worker isolation.
The CSP, resource routing, browser defaults and navigation restrictions have
not been changed. Future runtime diagnosis requires an independently verified
synthetic candidate and controlled tests; no existing personal profile should
be used. No OS security or network-containment conclusion follows.
