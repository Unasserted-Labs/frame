# Release a desktop application

Start with the [combined packages](distribution.md). Use a fresh publish directory and a stable, product-specific identity. Keep private keys in the operating system key store. Signing and notarization belong in a trusted release environment. Pull-request CI has no publisher credentials and never uploads a product to a store or a notary service.

## Rehearse an upgrade and rollback

Keep a verified copy of the previous installer or bundle and a backup of user data. Stop the app before switching releases. Check that the previous version can still read data written by the update. If a migration is irreversible, test restoring the backup and account for changes made since the backup.

To reproduce CI, use two trusted feeds in separate directories. From the current checkout, run the following with the dev.20 feed and a freshly built [current feed](distribution.md#build-and-verify-the-feed). Either feed can be a combined build or a local build for this host. On headless Linux, prefix the command with `xvfb-run -a`.

```sh
python eng/verify-release.py --previous artifacts/previous-feed --feed artifacts/feed
```

The [test](../eng/verify-release.py) publishes a framework-dependent app from each feed with separate package caches. It checks the runtime and bridge bytes against the packages, then installs the app in a temporary directory. A damaged update must leave the prior version runnable. A good update and a rollback from the retained publish must both load the matching page, complete a WebView round trip and preserve the same user history outside the installation. This exercises a portable directory replacement on each host. Test your actual installer and data migrations separately.

## Windows x64

Publish with `dotnet publish -c Release -r win-x64 --self-contained true -o ../published`. Include the installed app's static files and license notices. Install Inno Setup 6.4 or newer. Use the [installer definition](../eng/release/windows.iss) from this checkout. From the application directory in PowerShell, point `$frame` at that checkout and run the following example for MyApp.

```powershell
$compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
$source = (Resolve-Path ../published).Path
$options = @('/DProductId=com.example.myapp', '/DProductName=MyApp',
    '/DProductVersion=1.0.0', '/DExecutable=MyApp', "/DPublishDir=$source",
    "/O$PWD", "$frame\eng\release\windows.iss")
& $compiler @options
if ($LASTEXITCODE) { throw 'Installer build failed' }
```

This creates a per-user installer, Start menu shortcut and uninstaller. FRAME requires **Microsoft Edge WebView2 Runtime 122.0.2365.46 or later**. Its document filter uses [ICoreWebView2_22](https://learn.microsoft.com/microsoft-edge/webview2/reference/win32/icorewebview2_22), introduced in [SDK 1.0.2365.46](https://learn.microsoft.com/microsoft-edge/webview2/release-notes/sdk/1-0-2365-46). Setup checks the machine and current user registrations for a compatible [Evergreen runtime](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution). For offline machines, provision the Evergreen Standalone Installer before setup.

FRAME also checks the runtime selected by the WebView2 loader, including administrator overrides. Handle `FrameWindow.Failed` with `WindowFailureKind.RuntimeMissing` or `WindowFailureKind.RuntimeIncompatible` by prompting the user to install or update WebView2, then restart the app. If a policy selects an older runtime, ask the administrator to update that deployment. A native status panel can show recovery instructions without starting a browser. The installer tests cover malformed, missing and outdated versions with synthetic inputs and exercise installation with the runner's real runtime.

For distribution, sign your executable and first-party native libraries with [SignTool](https://learn.microsoft.com/windows/win32/seccrypto/signtool) before compiling. Verify the result with `signtool verify /pa /v`. Supply the Inno compiler with `/DSignRelease` and a named `/Srelease=...` signing command for setup and the uninstaller. For example, with the Windows SDK tools on PATH, use the following in place of the unsigned compiler invocation.

```powershell
$sign = 'signtool sign /sha1 ' + $thumbprint + ' /fd SHA256 /tr ' + $timestampUrl + ' /td SHA256 $f'
& $compiler /DSignRelease "/Srelease=$sign" @options
if ($LASTEXITCODE) { throw 'Signed installer build failed' }
signtool verify /pa /v .\MyApp-Setup.exe
if ($LASTEXITCODE) { throw 'Signature verification failed' }
```

Set `$thumbprint` to your certificate's thumbprint and `$timestampUrl` to your certificate provider's timestamp service.

### Windows upgrades

Keep `ProductId` and the installation directory stable. Use a numeric three- or four-part `ProductVersion`, such as `1.10.0`. Setup compares the components numerically, permits same-version repairs and blocks downgrades before copying files. For an intentional downgrade, a directory change or an installation made with the older template without ownership records, back up any local changes and uninstall the existing application first. Older installers themselves cannot enforce the new version check.

Setup records shipped paths and SHA-256 digests in the per-user uninstall entry. After a successful upgrade it removes unchanged files missing from the new publish, including retired Vite bundles and ordinary public assets. It skips modified retired files and leaves unrelated files in place. Keep mutable data in a separate user data directory. New releases replace files at paths they ship, and Inno's uninstaller can remove any path previously shipped by the product.

The [Windows installation test](../tests/native/installer.ps1) installs and launches one release twice, upgrades it and verifies that a refused downgrade leaves the newer release registered and runnable. It exercises recovery from a missing ownership record, then uninstalls the newer version and launches the previous one from its original installer. It checks for mixed assets and verifies that external settings survive removal.

For unattended setup, a failed preflight returns exit code `7`. Incomplete cleanup or a failure to save the ownership record returns `10` after installation. Close the application and rerun setup to retry removal of obsolete files. If the ownership record is missing, setup will refuse an in-place repair. Back up local changes, resolve the registry write failure, uninstall the application and install it again.

## macOS

Publish a self-contained directory on the target architecture. Use a distinct output path for each build. The [bundle helper](../eng/release/bundle-macos.py) handles the layout of a standard FRAME publish with external native libraries, including the native status item executable. It does not package arbitrary nested frameworks or extensions. Products that add them must adapt the bundle and signing order.

```sh
dotnet publish -c Release -r osx-arm64 --self-contained true -o ../published
python3 "$FRAME/eng/release/bundle-macos.py" ../published ../MyApp.app \
  --exe MyApp --id com.example.myapp --version 1.0.0
```

Set `FRAME` to the repository root. The default signature is ad hoc, for local testing. The example sets a macOS 15 minimum. Choose the oldest version you actually support with `--minimum-system`. Use `osx-x64` and a separate directory for Intel. Verify the target CPU, the minimum OS and [runtime requirements](https://learn.microsoft.com/dotnet/core/deploying/macos).

The helper puts native executables and libraries in `Contents/MacOS` and managed assemblies, configuration and web content in `Contents/Resources`. [Relative links inside the bundle](https://developer.apple.com/documentation/xcode/embedding-nonstandard-code-structures-in-a-bundle) preserve .NET lookup paths after installation. Preserve those links when copying or archiving the app. For a local HTML entry point, resolve its link before opening the window so WKWebView can read adjacent assets. See [Minimal](../samples/Minimal/Program.cs).

To produce a Developer ID build for distribution outside the App Store, use a new destination and add `--identity "Developer ID Application: Your Organization (TEAMID)"`. The helper signs embedded binaries before the bundle, enables the hardened runtime for that identity and allows .NET JIT compilation. To submit to Apple, also pass `--notary-profile PROFILE` using a previously configured notarytool keychain profile. This explicit option sends a zip to Apple, waits, staples the ticket to the app and validates it. Archive the stapled app for distribution. See [Apple's notarization guide](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution).

## Before a customer release

- Test each signed download on a clean machine under a standard user, with no SDK, build tools or previously cached app state. Check first run, second launch, upgrade, offline launch and removal.
- Exercise real shell activation, overflow menus, focus return, keyboard-only use, screen readers, high contrast, text scaling and multiple monitors at different scales. Test Explorer restart, sleep, screen lock, display removal, notification approval and denial, and Command-Q on Mac.
- Check failure recovery with an unavailable backend, account switching, expired credentials, renderer termination and owner shutdown. Keep privileged commands scoped to the active document.
- Run the repeated-open test on a representative desktop and inspect memory after close over a longer session. CI verifies repeated lifecycles. It cannot establish a product's long-term resource usage or usability with assistive technology.
