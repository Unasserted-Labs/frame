# How the desktop boundary works

## Lifecycle and threading

Enter FrameApp.Run from the original process thread. The Windows binding can create an STA thread. Linux and macOS need the real main thread, so awaiting an asynchronous server startup in Main and then entering the dispatcher is unsafe. A provider owns native creation, dispatch and shutdown. It may install a synchronization context. FrameApp registers each live window by ID and requires all window access on that dispatcher. Post schedules work from another thread and reports rejection during shutdown. Never wait synchronously on the dispatcher from a callback it is waiting for.

Opening an existing ID focuses it. Closing normally destroys native content, unregisters the ID and invalidates the bridge. Hide keeps both the document and its memory. Use hide-on-close only with a way back to the window. Background mode leaves the loop running until explicit exit or cancellation. Explicit exit forces native shutdown even with hidden windows. For an idle service with no windows, a Generic Host can own its own lifetime without entering a GUI loop at all.

SingleInstance.Acquire scopes an election mutex and an activation pipe to a user. A fixed one-byte request and reply keep the connection open through the Windows owner check. No secondary instance can forward arguments into an existing process. Dispose the lease after the UI loop returns. The handler should queue a focus operation and return quickly. A hung instance produces a timeout.

## Documents and authority

The built-in adapter disables devtools, broad browser permissions, unneeded media and file access, credential autofill and automatic certificate overrides. Keep OS WebViews patched. Native event handlers cancel unapproved navigation even on policy exceptions. File pages are limited to their entry document. HTTP pages require literal loopback, exact port and explicitly allowed paths. A popup is always suppressed. Applications can provide an external link callback, limited to non-loopback HTTP(S), then narrow destinations through SystemBrowser.TryOpen. Never automatically hand off an untrusted redirect, a pairing URL or a bearer credential.

Load FrameScript.Source before application scripts. Register only fixed zero-argument commands with Bind during configuration. Requests carry a version, strictly increasing integer, command and random per-load token. The top JS context alone gets that challenge. Input is length bounded, has a fixed shape and rejects replays. A modal dialog can process a second navigation while still open. The binding checks the document token again after returning and discards results after navigation or close. Responses carry strings or null. Avoid concurrent calls, and never return account tokens, arbitrary file contents or executable code.

The host must exclusively own its HTTP endpoint before creating a window. Serve only trusted assets with a restrictive CSP including frame-src 'none', frame-ancestors 'none', object-src 'none' and base-uri 'none'. A top-level script compromise can use every command exposed to that document. Linux native event URLs cannot identify a child frame independently. The challenge complements frame blocking. Disable commands for remote or user-supplied pages. The adapter exposes no reflection, generic process invocation or filesystem bridge.

## Native services

Dialog cancellation returns null. Unsupported providers throw NotSupportedException. OS notification acceptance does not establish delivery. Desktop policies, permissions and focus modes can prevent display. The optional tray assembly has its own platform event loop and uses OS facilities independently of the browser provider. On GTK keep the tray and the WebView in separate processes. An XEmbed tray icon needs a compatible desktop shell. A bare display is insufficient.
