# How the desktop boundary works

## Lifecycle and threading

Enter FrameApp.Run from the original process thread. The Windows binding can create an STA thread. Linux and macOS need the real main thread, so awaiting an asynchronous server startup in Main and then entering the dispatcher is unsafe. A provider owns native creation, dispatch and shutdown. Use Post explicitly after asynchronous work. FrameApp registers each live window by ID and requires all window access on that dispatcher. Check the return value of `FrameApp.Post`. If the dispatcher rejects the action, it returns false and FRAME will never replay that action. Never wait synchronously on the dispatcher from a callback it is waiting for.

A provider must queue an accepted action for a later dispatcher turn. Returning false means it did not take ownership. If a wake fails, FRAME keeps its own pending callbacks in order and retries with backoff up to 250 ms between attempts. Application posts return false while the queue is blocked. Retry ends when the dispatcher accepts the work or the loop shuts down. A provider that permanently loses dispatch must end its loop. FRAME cannot run UI work on a worker thread.

Opening an existing ID focuses it. Closing normally destroys native content, unregisters the ID and invalidates the bridge. Hide keeps both the document and its memory. Use hide-on-close only with a way back to the window. Background mode leaves the loop running until explicit exit or cancellation. Explicit exit forces native shutdown even with hidden windows. For an idle service with no windows, a Generic Host can own its own lifetime without entering a GUI loop at all.

SingleInstance.Acquire scopes an election mutex and an activation pipe to a user. A fixed one-byte request and reply keep the connection open through the Windows owner check. No secondary instance can forward arguments into an existing process. Dispose the lease after the UI loop returns. The handler should queue a focus operation and return quickly. A hung instance produces a timeout.

## Documents and authority

FRAME restricts WebView capabilities per platform. Browser permission defaults differ, so enforce application policy with response headers as well. Keep OS WebViews patched. Native event handlers cancel unapproved navigation even on policy exceptions. File pages are limited to their entry document. HTTP pages require literal loopback, exact port and explicitly allowed paths. A popup is always suppressed. Applications can provide an external link callback, limited to non-loopback HTTP(S), then narrow destinations through SystemBrowser.TryOpen. Never automatically hand off an untrusted redirect, a pairing URL or a bearer credential.

Load FrameScript.Source before application scripts. Register a fixed command list for each document. Requests carry a version, strictly increasing integer, command and random per-load token. Only the top JS context receives that challenge. FRAME bounds message size, validates the envelope and rejects replays. A modal dialog can process a second navigation while open. Recheck the active document after a dialog and discard late results after navigation or close. [Bridge contracts](bridge.md) covers synchronous commands and concurrent asynchronous calls. Never return account tokens, arbitrary file contents or executable code.

The host must exclusively own its HTTP endpoint before creating a window. Serve only trusted assets with a restrictive CSP including frame-src 'none', frame-ancestors 'none', object-src 'none' and base-uri 'none'. A top-level script compromise can use every command exposed to that document. Linux native event URLs cannot identify a child frame independently. The challenge complements frame blocking. Disable commands for remote or user-supplied pages. The adapter exposes no reflection, generic process invocation or filesystem bridge.

## Native services

Dialog cancellation returns null. Unsupported providers throw NotSupportedException. OS notification acceptance does not establish delivery. Desktop policies, permissions and focus modes can prevent display. The optional tray assembly has its own platform event loop and uses OS facilities independently of the browser provider. On GTK keep the tray and the WebView in separate processes. An XEmbed tray icon needs a compatible desktop shell. A bare display is insufficient.

## Provider constraints observed during integration

* The Linux binding reports the top URI for messages originating in a subframe. A provider that can identify the exact sending frame would reduce the burden on the application. Keep child frames out of privileged pages even with such a provider.
* An approved document navigation pauses commands and events and cancels outstanding work. If the latest load stops before commit, report `NavigationCancelled` with the surviving document URI. Discard cancellations from superseded loads. The original page keeps its challenge, event channel and replay counter. A canceled WebKit redirect can finish the original document. A fragment can change without a new document. Rotate the challenge only after a committed load.
* Denied navigations never invoke an external link handler. Only suppressed popup events from an active document can request that handoff. A popup event alone cannot establish user intent. Use a narrow destination policy.
* Linux restricts local file access, data navigation and media permissions. Private browsing is the default. WebStorage.Persistent opts into a persistent profile. Windows reuses a WebView2 environment and an app-specific data directory. WebKit uses the OS application identity. Use separate names and bundle identifiers for distinct applications. Private browsing can still write engine files to disk. It does not provide a separate tenant boundary.
* A native startup error can surface as an exception. A document or renderer failure revokes the page, cancels requests and raises Failed on the dispatcher. Retry replaces the native view and reloads the original options. An HTTP endpoint requiring a fresh credential needs a fresh window and launch URL instead. A browser process exit may affect several views, each with its own failure event.
* Windows hides the controller on minimize, requests a lower memory target when supported and attempts suspension on demand. GTK relies on throttling of unmapped views. AppKit hides the view and can suspend media. Hidden WebViews can still hold memory and execute script. The native status panel creates no browser instance.
* Windows, Linux and macOS have different notification and tray facilities. Validate actual OS delivery and signing on target desktops. Keep GTK tray and GTK windows in separate processes.

See [runtime design](../DESIGN.md) for provider ownership and [benchmarks](../benchmarks) for matched comparisons.
