# Build a menu bar application for macOS

Start with [a packaged .NET application](distribution.md). FRAME uses AppKit windows and WKWebView. Enter the application loop on the process main thread. A background owner can run a menu independently of the browser and desktop loop.

## Menu bar ownership

`FrameTray.Create` starts the native `frame_tray` executable beside the app. It owns an `NSStatusItem` and its own main thread. The owner sends labels and status snapshots over a private pipe. Menu clicks return item indices, never executable code. Both normal disposal and a closed owner pipe remove the status item. Keep public status text short and keep secrets out of labels, notifications and flyouts.

Use the first menu item's `Flyout` provider for a native `NSPopover`. A click opens the latest snapshot. Right-click or Control-click opens the full menu. Without an activation override, the first click opens the full menu too. Check state providers run when opening that menu. Call `RefreshFlyout` after updating the cached state to refresh a visible popover. A null snapshot dismisses an open popover. A null snapshot on initial activation falls back to the primary command.

For HTML or React content use `OnFlyoutClick` on the first item and leave `Flyout` unset. On the renderer's dispatcher, pass the supplied anchor directly to `FrameApp.ToggleFlyout`. The coordinates are signed macOS points relative to the top-left of the primary display. The renderer uses a transient borderless `NSPanel` with WKWebView below the status item. Escape and loss of key-window focus apply the configured dismissal policy. See the [React example](../samples/React/Program.cs).

Callbacks execute on the managed pipe reader. Use `FrameApp.Post` for all changes to the window. Never wait on the main thread from a callback. Dispose the tray when its owner exits. Command-Q requests application termination and closing a window applies that window's dismissal policy.

## Storage and notifications

`WindowOptions.Storage` defaults to `WebStorage.Ephemeral`. These windows share a nonpersistent store within a running host. Set `WebStorage.Persistent` to use WebKit's default application store. Use a stable, unique bundle identifier for the application. Persistent storage is still origin-specific. A new loopback port is a different origin. Keep account data in the application's own authenticated backend.

Notifications use UserNotifications and request authorization on first explicit use. The process needs an application bundle identity. Check `Features.Notifications` before calling `FrameApp.Notify`. This feature is unavailable on unbundled command-line builds even if you requested notifications at startup. `TryNotify` returns false without an identity and true when queued. Authorization, Focus settings and system delivery policy still apply.

## Release checks

Keep `frame_tray` executable beside the app host in `Contents/MacOS`, including for single-file .NET publishes. Sign the helper with the other embedded executables before signing the bundle. Verify the final app on a clean Mac, including denial and approval of notification permissions. Exercise menu actions, VoiceOver, Escape, relaunch, Command-Q and a secondary display. Confirm a killed owner leaves no icon and that a retained view cannot survive a change of account.

Run `python3 tests/native/macos.py` in a logged-in macOS session. It invokes real AppKit controls and checks owner disconnect, popover refresh, dismissal, both storage modes and the termination delegate. It does not inject system mouse clicks or grant notification permission.
