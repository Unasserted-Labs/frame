# Build an application with FRAME packages

Get the `frame-universal-feed` artifact from the same verified build as your source. Extract its six NuGet packages to a directory named `feed` in a new workspace. These commands use that directory locally. They do not register a global package source.

Install the .NET 10 SDK and the runtime dependencies for the target platform listed in the [build guide](../README.md#build). For the React template also install Node.js 22 with npm. Create `NuGet.Config` next to the `feed` directory.

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="frame" value="./feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="frame"><package pattern="UnassertedLabs.Frame*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
```

From that workspace, install the template package and create an app.

```sh
dotnet new install ./feed/UnassertedLabs.Frame.Templates.0.1.0-dev.18.nupkg
dotnet new frame-react -n MyApp
cd MyApp
dotnet run
```

The first React build runs `npm ci` from the included lockfile and builds the UI with Vite. The .NET process serves the compiled files on an ephemeral loopback port. It exposes a folder picker to that window. Node is only a build dependency. Use `dotnet new frame-html -n MyApp` for local files without a server or npm. The HTML template includes the matching bridge script. Refresh it from the matching FRAME release when upgrading `FrameVersion.props`.

For an existing `frame-html` project, refresh `frame.js` from the matching build. In the generated project file set both `CopyToOutputDirectory` and `CopyToPublishDirectory` to `Always` for `index.html;frame.js;app.js`. This prevents restored files with older timestamps from leaving stale scripts in a reused output directory.

## Publish from a single feed

Run each command from the application directory. Use the universal feed for cross-publishing and separate output directories. A publish can succeed even when the selected feed has no native host for the target. Check for `frame_host.dll` on Windows, `libframe_host.dylib` on macOS or `libframe_host.so` on Linux before packaging.

```sh
dotnet publish -c Release -r win-x64 --self-contained true -o ../publish/windows
dotnet publish -c Release -r osx-arm64 --self-contained true -o ../publish/mac-arm64
dotnet publish -c Release -r osx-x64 --self-contained true -o ../publish/mac-x64
dotnet publish -c Release -r linux-x64 --self-contained true -o ../publish/linux
```

These are publish directories. Test the final installer or signed application bundle on the target OS. Windows still needs the WebView2 Runtime. On macOS keep the executable `frame_tray` beside the application, including with a single-file publish. Make sure it has execute permission and sign it with the other embedded code. An Intel Mac and an Apple Silicon Mac use different .NET app hosts even though FRAME's native macOS binaries contain both architectures.

## Build and verify the feed

For local work in the FRAME repository, run `python eng/pack.py` on the host system. The default destination is `artifacts/feed`. Local packages and their template pins carry a runtime suffix such as `0.1.0-dev.18-win-x64`. They cannot collide with the combined package of the same base version in NuGet's cache. Set `FrameVersion` accordingly in consumers with an explicit version property. The probe version is reserved for tests. Use a fresh cache or bump the package version after changing the source and rebuilding a feed.

For a combined build, unpack each CI development feed from the same Git revision into separate directories below `artifacts/platforms`. In a checkout of that revision with Linux build dependencies, run the following commands.

```sh
python eng/pack.py artifacts/universal --platforms artifacts/platforms
xvfb-run -a python eng/verify-package.py --feed artifacts/universal --cross --templates
```

The packer checks the source package IDs, versions and repository commit, takes the native files at the expected paths and builds all managed assemblies from the checkout. It stops on missing or duplicate input packages. Use only trusted CI artifacts. The metadata checks do not authenticate a package.

Verification restores an independent application from an empty package cache, runs ordinary and single-file publishes and builds and launches both installed templates. The cross-publish step checks native asset selection for each runtime. It does not run foreign executables. No package is pushed to a public registry.
