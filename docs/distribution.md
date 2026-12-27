# Build an application with FRAME packages

## Install the preview

Install the .NET 10 SDK and your platform's [runtime dependencies](../README.md#build). Use NuGet.org as the package source.

```sh
dotnet new install UnassertedLabs.Frame.Templates@0.1.0-preview.1
dotnet new frame-html -n MyApp
dotnet run --project MyApp
```

The HTML starter loads local files. No Node.js or HTTP server is needed. The first command installs both templates for your user. Installing a template and restoring the application's dependencies are separate operations. Keep NuGet.org enabled for application restores, including on build agents.

## Add FRAME to an existing project

Templates are optional. For a .NET 10 project, run this command in the project directory.

```sh
dotnet add package UnassertedLabs.Frame.Desktop --version 0.1.0-preview.1
```

Desktop brings in the core, native host and tray packages. Add `UnassertedLabs.Frame.AspNetCore` at the same version if using its web hosting helpers. For [optional TypeScript generation](bridge.md#generating-typescript-declarations), add `UnassertedLabs.Frame.TypeScript` to the project that emits declarations. See the [minimal application](../README.md#frame).

## Test an unpublished CI build

Extract **frame-universal-feed** into an empty folder. Its NuGet.Config maps FRAME to the seven local packages for projects beneath it. Use the template package path with `dotnet new install` and keep the feed available for subsequent restores. For a project elsewhere, add the extracted folder as a source in your repository's NuGet configuration. For example, if that file already exists and the packages are in a sibling folder, run the following command from the repository root. Match the filename casing on disk.

```sh
dotnet nuget add source ../frame-universal-feed --name frame --configfile ./NuGet.Config
```

If your repository uses package source mapping, map `UnassertedLabs.Frame*` to `frame`. Preserve your existing mappings for other dependencies. For a build available on an already configured feed, the usual NuGet package command suffices.

## Keep the bridge in sync

The desktop host and the page's `frame.js` speak the same [message protocol](bridge.md). Both ship in the core NuGet package. Generated projects pin the FRAME version in `FrameVersion.props`. Update it once to upgrade the packages. Reinstalling templates affects future projects only.

* For plain files, the HTML template sets `<FrameCopyBridge>true</FrameCopyBridge>` in its project file. The restored package supplies `frame.js` at the root of the build and publish outputs. Load it before your application script. This option is off by default in other projects.
* To migrate an older HTML starter, add that property inside a `PropertyGroup`, remove `frame.js` from the copied files and retire the old script after checking for local edits. Keep `CopyToOutputDirectory="Always"` and `CopyToPublishDirectory="Always"` on `index.html;app.js`.
* For ASP.NET Core, `web.MapFrameScript()` serves the embedded client at `/frame.js`. Other hosts can serve `FrameScript.Source` directly. Invalidate any cached copies when deploying an update.

## Edit and inspect a running application

In either generated starter, run `dotnet run -- --devtools` from the project directory for a Debug build with local inspection enabled. Press F12 on Windows or Linux. On macOS 13.3 or later use Safari's Develop menu. In your own host, set `WindowOptions.EnableDeveloperTools` only on windows you intend to inspect during development. The default is off. Use a Release build for distribution. A Debug publish with `--no-build` reuses the original Debug executable, including any inspection switch.

For the optional React starter, install Node.js 22 and npm. Run the following commands in your workspace.

```sh
dotnet new frame-react -n ReactApp
cd ReactApp
npm run dev
```

The generated project installs dependencies from its lockfile on first build. This command starts a Debug desktop host and Vite. The window loads from the .NET loopback server, uses the real bridge and receives frontend updates as you edit. Restart for C# changes. Use `npm run dev -- --devtools` for inspection. Run only trusted frontend code with native commands enabled.

Use `npm run preview` after `npm ci` for a browser-only preview. The native picker is disabled there. The two modes use loopback port 5173 and run one at a time. Close the desktop window or stop the preview before switching. Ordinary builds and publishes compile the UI into static files. End users do not need Node.js.

## Publish from a single feed

Run each command from the application directory. Use the universal feed for cross-publishing and separate output directories. With an explicit runtime identifier, publish fails with `FRAME001` if the restored package lacks the selected native host. Use a clean output directory when downgrading. Check for `frame_host.dll` on Windows, `libframe_host.dylib` on macOS or `libframe_host.so` on Linux in ordinary publishes before packaging. A single-file build can embed the host.

```sh
dotnet publish -c Release -r win-x64 --self-contained true -o ../publish/windows
dotnet publish -c Release -r osx-arm64 --self-contained true -o ../publish/mac-arm64
dotnet publish -c Release -r osx-x64 --self-contained true -o ../publish/mac-x64
dotnet publish -c Release -r linux-x64 --self-contained true -o ../publish/linux
```

These are publish directories. Test the final installer or signed application bundle on the target OS. Windows still needs the WebView2 Runtime. On macOS keep the executable `frame_tray` beside the application, including with a single-file publish. Make sure it has execute permission and sign it with the other embedded code. An Intel Mac and an Apple Silicon Mac use different .NET app hosts even though FRAME's native macOS binaries contain both architectures.

## Build and verify the feed

For local work in the FRAME repository, run `python eng/pack.py` on the host system. The default destination is `artifacts/feed`. Local packages and their template pins carry a runtime suffix such as `0.1.0-preview.1-win-x64`. They cannot collide with the combined package of the same base version in NuGet's cache. Set `FrameVersion` accordingly in consumers with an explicit version property. The probe version is reserved for tests. Use a fresh cache or bump the package version after changing the source and rebuilding a feed.

For a combined build, unpack each CI development feed from the same Git revision into separate directories below `artifacts/platforms`. In a checkout of that revision with Linux build dependencies, run the following commands.

```sh
python eng/pack.py artifacts/universal --platforms artifacts/platforms
xvfb-run -a python eng/verify-package.py --feed artifacts/universal --cross --templates
```

The packer checks the source package IDs, versions and repository commit, takes the native files at the expected paths and builds all managed assemblies from the checkout. It stops on missing or duplicate input packages. Use only trusted CI artifacts. The metadata checks do not authenticate a package.

Verification restores an independent application from an empty package cache, runs ordinary and single-file publishes and builds and launches both installed templates. It also removes each starter's entry script and checks for a [frontend startup failure](frontend.md). The cross-publish step checks native asset selection for each runtime. It does not run foreign executables. These verification commands do not publish packages.

Before distributing an application, [rehearse an upgrade and rollback](release.md#rehearse-an-upgrade-and-rollback) with the previous and current packages.

## Publish FRAME to NuGet.org

The Verify FRAME workflow publishes only an explicit release from `main`. Set the package version in Directory.Build.props, update the installation examples and package README, and use a release commit with a single line such as `Release FRAME 0.1.0-preview.1`. The version in that message must match the project version. Normal pushes and pull requests never publish.

Configure either NuGet Trusted Publishing for `Unasserted-Labs/frame`, workflow `verify.yml`, with the NuGet profile name in the Actions secret `NUGET_USER`, or an Actions secret `NUGET_API_KEY` scoped to new packages and versions matching `UnassertedLabs.Frame*`. Use only the intended package owner's credentials.

The release job consumes the verified universal feed from this run after the platform, distribution and compatibility checks. It validates all seven packages before the first push. After publishing it downloads each version from NuGet.org and checks the contents. If indexing or credentials interrupt publication, rerun the publish job on that same commit. It skips an existing version only after checking its contents.
