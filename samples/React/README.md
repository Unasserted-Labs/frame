# React folder picker

A small TypeScript and Tailwind app calls a native folder picker through FRAME. The page displays a path in memory. Cancelling the dialog keeps the previous selection. Closing the window shuts down both the desktop loop and the local server.

From the repository root, use the .NET 10 SDK, Node 22.12+ and the system WebView prerequisites listed in the main README.

```sh
npm --prefix samples/React ci
npm --prefix samples/React run build
dotnet run -c Release --project samples/React
```

For live frontend updates, run `npm --prefix samples/React run dev` after `npm ci`. This starts Vite on loopback port 5173 and a Debug desktop window with the real bridge. Use `npm --prefix samples/React run dev -- --devtools` for inspection. For a browser-only preview with the picker disabled, stop the app and use `npm --prefix samples/React run preview`. Restart for C# edits.

For the Release sample above, rebuild the web assets before running or publishing after a UI change. To verify React mounting and the native round trip without opening a picker, append `-- --smoke` to the last command. This still requires a graphical session. The smoke run closes itself after receiving the acknowledgement and fails if the window never confirms readiness.

In projects created by `dotnet new frame-react`, each ordinary .NET build and publish runs TypeScript and Vite automatically. Put static assets under `public/` and reserve `dist/` for Vite output. Keep the SDK's `obj/` directory between incremental publishes so it can remove retired assets from an existing destination. For a clean release, publish to an empty directory. See [the TypeScript bridge guide](../../docs/bridge.md#using-typescript) to add typed commands.

Upgrading FRAME packages leaves an existing app's generated code unchanged. For projects created with dev.9, remove the `FrontendSource` item and replace the `BuildFrontend` and `IncludeFrontend` targets with the [current BuildFrontend target](../../templates/content/React/FrameStarter.csproj). Merge [desktop.ts](desktop.ts) into the app's TypeScript declarations, retaining your own command signatures.

In a normal build the .NET host chooses an available loopback port and serves only the built assets and the FRAME client script. The script loads before the React entry point. React checks both the current ready flag and the ready event to handle either startup order. A browser visiting the same page lacks the native channel, so the picker stays disabled. There is no HTTP route for opening dialogs.

## Windows notification area and macOS menu bar

After the frontend build, run `dotnet run -c Release --project samples/React -- --tray` from the repository root. Activate the icon for a React shortcut panel or use the context menu to open the full folder picker or quit. The local server starts with the app. The browser starts on demand. The flyout only binds its own three commands. Pass `--tray --smoke` to verify the flyout bridge without a menu bar or taskbar click.
