# Desktop runtime review

## What an application buys

Reference UnassertedLabs.Frame.Desktop and call FrameDesktop.Create. The composition root in Factory.cs chooses the implementation. The core owns window identity, thread access, navigation, document challenges, command binding and cancellation. It has no browser, tray or ASP.NET dependency. Consumers use FrameScript and the frameDesktop JS API. The transport below that script can change inside FRAME.

The current native adapter runs the operating system WebView through PhotinoX. The package is a runtime dependency. Its compile assets are private to the composition project. Direct adapter references are for backend authors. A replacement implements IDesktopBackend and INativeWindow, maps UI threading and lifetime, suppresses popups, reports committed navigation accurately and supplies the matching JS transport. Change the factory and packaging together. Tray, startup and process supervision have separate implementations and can change independently.

Keep package identities, public .NET signatures, JS events, command behavior, resource layout and supported capabilities compatible across upgrades. Pin a new package version, restore and rebuild the application distribution. No application code or provider selection is involved. Existing installed binaries do not upgrade themselves. Changes requiring consumer edits need a major release after 1.0 and an explicit migration before 1.0. Never reuse a package version for a different build.

## Why a process per visible role

A hidden WebView can retain a browser engine. A resident owner runs services and the tray. A renderer process owns the UI loop and exits on last close, releasing its native allocations. This also avoids running two GTK loops in one process. Costs include a second managed runtime while open and extra latency to reopen. Measure the whole process tree, including browser helpers.

Acquire DesktopSession before reading or updating shared application state. Background duplicates exit quietly. A foreground duplicate signals the current user’s owner through SingleInstance. Requests during boot are coalesced until Start. The app supplies an initial launch line per role after listeners are bound. It must validate that line before creating a window. Only focus follows over private stdin. EOF stops the UI, including after an owner crash. QuitRequested distinguishes application quit from window close. Stop callbacks request shutdown without waiting. Disposal closes pipes and bounds renderer shutdown.

The first tray action opens or focuses the main role. Additional commands belong to the application. Without a tray, the final close stops the host. A background launch requires tray support. Linux waits for asynchronous XEmbed registration. Windows startup is opt-in via a checked tray command for a packaged GUI launcher. Only the quoted executable and --background are registered under the current user's Run key. Moving the executable requires opting in again. Fixed lifecycle events rotate at 256 KiB with one backup under LocalApplicationData/<appId>/logs. No URLs, paths, arguments or exception text are accepted.

## What proves the boundary

The SDK compares existing package APIs to dev.4. From the next baseline include Desktop in that comparison. Native jobs use the production feed. The separate eng/probe.py test packs a different Desktop implementation with no PhotinoX project, publishes each consumer with that version, checks dependencies and files, then drives the actual mounted handler through the document challenge. This proves composition and binding. The probe simulates a document, so native rendering, focus, picker, navigation and memory tests remain required for a replacement. Never distribute the probe feed.
