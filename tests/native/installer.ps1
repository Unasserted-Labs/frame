# Use a fresh, per-run identity and explicitly select a temporary install location.
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP ("Frame-" + [guid]::NewGuid().ToString("N"))
$source = Join-Path $root 'published'
$install = Join-Path $root 'installed'
$name = Split-Path $root -Leaf
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (!(Test-Path $iscc)) {
    choco install innosetup --yes --no-progress
    if ($LASTEXITCODE) { throw "Inno Setup installation failed" }
}
dotnet publish samples/Minimal -c Release -r win-x64 --self-contained true -o $source
if ($LASTEXITCODE) { throw "Publish failed" }
& $iscc /Qp "/DProductName=$name" "/DProductId=org.frame.$name" /DProductVersion=1.0.0 /DExecutable=Minimal "/DPublishDir=$source" "/O$root" eng/release/windows.iss
if ($LASTEXITCODE) { throw "Setup compilation failed" }
function Invoke-TestProgram([string]$File, [string[]]$Options) {
    $process = Start-Process -FilePath $File -ArgumentList $Options -PassThru
    if (!$process.WaitForExit(90000)) { $process.Kill(); throw "$File timed out" }
    if ($process.ExitCode) { throw "$File exited with $($process.ExitCode)" }
}
$quiet = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
& $iscc /Qp "/O$root" tests/native/webview2-check.iss
if ($LASTEXITCODE) { throw "WebView2 version test compilation failed" }
Invoke-TestProgram "$root\WebView2Check.exe" $quiet
Invoke-TestProgram "$root\Minimal-Setup.exe" ($quiet + @("/DIR=`"$install`""))
try {
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
} finally {
    Invoke-TestProgram "$install\unins000.exe" $quiet
}
if (Test-Path "$install\Minimal.exe") { throw "App remained after uninstall" }
