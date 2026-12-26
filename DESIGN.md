# Desktop runtime review

## Where to change behavior

| Concern | Owner | Tests |
|---|---|---|
| Window identity and UI thread access | [FrameApp](src/Frame/FrameApp.cs) and [FrameWindow](src/Frame/FrameWindow.cs) | Lifetime, WindowOwnershipTests |
| Navigation policy and command lifetime | [WindowOptions](src/Frame/WindowOptions.cs) and [Document](src/Frame/Document.cs) | DocumentTests, DocumentLifetimeTests |
| View failure and replacement | [Recovery](src/Frame/Recovery.cs) | WindowRecoveryTests, tests/native/Recovery |
| Typed asynchronous commands | [AsyncCommands](src/Frame/AsyncCommands.cs) | BridgeTests, tests/bridge.mjs |
| JSON requests and replies | [BridgeProtocol](src/Frame/BridgeProtocol.cs) and [Frame.js](src/Frame/Frame.js) | DocumentTests, tests/bridge.mjs |
| Callback scheduling and platform windows | [NativeDispatcher](src/Frame.Native/NativeDispatcher.cs) and [native](native) | NativeDispatcherTests, tests/native |
| Icon interaction and native flyouts | [Frame.Tray](src/Frame.Tray) | TrayFlyoutTests, WindowsPopupTests |
| Process ownership and service startup | [DesktopSession](src/Frame.Desktop/DesktopSession.cs) and [DesktopHosting](src/Frame.AspNetCore/DesktopHosting.cs) | DesktopStartupTests, Hosting |

Frame and Frame.Tray work independently. Frame.Native and Frame.AspNetCore each depend on Frame. Frame.Desktop assembles the platform provider and tray. Keep application data and frontend choices in the consumer. The [isolation tests](tests/Frame.Tests/Isolation.cs) check these dependency boundaries.

## Public API and platform boundary

Reference UnassertedLabs.Frame.Desktop and call FrameDesktop.Create. The composition root in Factory.cs chooses the implementation. The core owns window identity, thread access, navigation, document challenges, command binding and cancellation. It has no browser, tray or ASP.NET dependency. Consumers use FrameScript and the frameDesktop JS API. The transport below that script can change inside FRAME.

Frame.Native implements IDesktopBackend and INativeWindow. Native functions are declared in [frame.h](native/frame.h). Each platform compiles only its own source file. The bridge uses UTF-8 strings borrowed for a single call and numeric window IDs. A picker returns a separately allocated string that Host.Free releases. The callback context lives until frame_run returns. Native code queues a wake signal for worker posts. Keep the same thread for all other operations.

Window creation starts at Show, after configuration and subscription. The platform reports navigation policy synchronously. Native messages are copied and posted to the UI queue so modal dialogs run after the WebView callback returns. A generation check rejects queued messages from a prior navigation. Document.cs independently validates the origin, challenge and request sequence. Frame.js uses string messages on WebView2 and typed WebKit arguments on macOS and Linux. The original call API and the asynchronous invoke API share one document sequence.

Keep package identities, public .NET signatures, JS events, command behavior, resource layout and supported capabilities compatible across upgrades. Pin a new package version, restore and rebuild the application distribution. See the README for the dev.9 storage migration. Existing installed binaries do not upgrade themselves. Changes requiring consumer edits need a major release after 1.0 and an explicit migration before 1.0. Never reuse a package version for a different build.

## Why a process per visible role

A hidden WebView can retain a browser engine. A resident owner runs services and the tray. A renderer process owns the UI loop and exits on last close, releasing its native allocations. This also avoids running two GTK loops in one process. Costs include a second managed runtime while open and extra latency to reopen. Measure the whole process tree, including browser helpers.

Acquire DesktopSession before reading or updating shared application state. Background duplicates exit quietly. A foreground duplicate signals the current user’s owner through SingleInstance. Requests during boot are coalesced by role until Ready. Start combines StartTray and Ready. The app supplies an initial launch line per role after listeners are bound. It must validate that line before creating a window. Only focus follows over private stdin. EOF stops the UI, including after an owner crash. QuitRequested distinguishes application quit from window close. Stop callbacks request shutdown without waiting. Disposal closes pipes and bounds renderer shutdown.

The first tray action opens or focuses the main role. Additional commands belong to the application. Without a tray, the final close stops the host. A background launch requires tray support. Linux waits for asynchronous XEmbed registration. Windows startup is opt-in via a checked tray command for a packaged GUI launcher. Only the quoted executable and --background are registered under the current user's Run key. Moving the executable requires opting in again. Fixed lifecycle events rotate at 256 KiB with one backup under LocalApplicationData/<appId>/logs. No URLs, paths, arguments or exception text are accepted.

## Startup and retention

For a foreground launch, PrepareMain may start the child process early. It supplies no application URL or credentials until Ready. Dispose closes an unused prepared process. For an in-process host, RunDesktopParallel lets a worker start the host while the original UI thread enters the dispatcher. Keep services that need thread affinity on the sequential RunDesktop path.

Use distinct IDs for content with different authority. An existing ID always reuses its document, even if new options were passed to Open. Keep the default Destroy for sensitive data. For short-lived reuse, Dismiss applies Adaptive retention and a later Open cancels the expiry. Explicit Close, owner loss or application exit destroys the view. A host can call ReleaseRetainedWindows on account change, lock or memory pressure. Applications must signal those transitions. Do not depend on an inactive renderer to refresh access control. The frame-resumed event can refresh non-sensitive status data.

## Verification

API validation compares Frame, Frame.Tray, Frame.Desktop and Frame.AspNetCore with dev.6. Frame.Native is new. Direct use of the retired provider is outside that compatibility check. The production publish test checks for the RID asset and rejects old provider dependencies. The optional eng/probe.py uses a separate simulated backend to test the consumer's mounted handler. Never distribute a probe feed.
