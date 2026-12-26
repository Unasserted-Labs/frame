# React folder picker

A small TypeScript and Tailwind app calls a native folder picker through FRAME. The page displays a path in memory. Cancelling the dialog keeps the previous selection. Closing the window shuts down both the desktop loop and the local server.

From the repository root, use the .NET 10 SDK, Node 22.12+ and the system WebView prerequisites listed in the main README.

```sh
npm --prefix samples/React ci
npm --prefix samples/React run build
dotnet run -c Release --project samples/React
```

Rebuild the web assets before running or publishing after a UI change. To verify React mounting and the native round trip without opening a picker, append `-- --smoke` to the last command. This still requires a graphical session. The smoke run closes itself after receiving the acknowledgement and fails if the window never confirms readiness.

The .NET host chooses an available loopback port and serves only the built assets and the FRAME client script. The script loads before the React entry point. React checks both the current ready flag and the ready event to handle either startup order. A browser visiting the same page lacks the native channel, so the picker stays disabled. There is no HTTP route for opening dialogs.

## Windows notification area and macOS menu bar

After the frontend build, run `dotnet run -c Release --project samples/React -- --tray` from the repository root. Activate the icon for a React shortcut panel or use the context menu to open the full folder picker or quit. The local server starts with the app. The browser starts on demand. The flyout only binds its own three commands. Pass `--tray --smoke` to verify the flyout bridge without a menu bar or taskbar click.
