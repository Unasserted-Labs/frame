# Use a fresh, per-run identity and explicitly select a temporary install location.
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP ("Frame-" + [guid]::NewGuid().ToString("N"))
$source = Join-Path $root 'published'
$install = Join-Path $root 'installed app'
$name = Split-Path $root -Leaf
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\org.frame.${name}_is1"
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (!(Test-Path $iscc)) {
    choco install innosetup --yes --no-progress
    if ($LASTEXITCODE) { throw "Inno Setup installation failed" }
}
dotnet publish samples/Minimal -c Release -r win-x64 --self-contained true -o $source
if ($LASTEXITCODE) { throw "Publish failed" }
function Build-Installer([string]$Version) {
    & $iscc /Qp "/DProductName=$name" "/DProductId=org.frame.$name" "/DProductVersion=$Version" /DExecutable=Minimal "/DPublishDir=$source" "/O$root" "/FSetup-$Version" eng/release/windows.iss
    if ($LASTEXITCODE) { throw "Setup $Version compilation failed" }
}
function Invoke-TestProgram([string]$File, [string[]]$Options, [int]$ExpectedExit = 0) {
    Write-Host "Running $(Split-Path $File -Leaf), expecting exit $ExpectedExit"
    $process = Start-Process -FilePath $File -ArgumentList $Options -PassThru
    if (!$process.WaitForExit(90000)) { $process.Kill(); throw "$File timed out" }
    if ($process.ExitCode -ne $ExpectedExit) { throw "$File exited with $($process.ExitCode), expected $ExpectedExit" }
}
function Remove-TestInstallation {
    # Inno can select a new numeric suffix during an immediate reinstall.
    $uninstaller = (Get-ItemPropertyValue -LiteralPath $key -Name UninstallString).Trim('"')
    if ((Split-Path $uninstaller -Parent) -ne $install -or
        (Split-Path $uninstaller -Leaf) -notmatch '^unins[0-9]+\.exe$') {
        throw "Unexpected test uninstaller path $uninstaller"
    }
    Invoke-TestProgram $uninstaller $quiet
    # The uninstaller finishes deleting its own image asynchronously.
    for ($i = 0; $i -lt 100 -and (Test-Path -LiteralPath $uninstaller); $i++) {
        Start-Sleep -Milliseconds 100
    }
}
function Assert-Content([string]$Path, [string]$Expected) {
    if ((Get-Content -LiteralPath "$install\$Path" -Raw).Trim() -cne $Expected) {
        throw "Unexpected contents of $Path"
    }
}
$quiet = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$installOptions = $quiet + @("/DIR=`"$install`"")
& $iscc /Qp "/O$root" tests/native/webview2-check.iss
if ($LASTEXITCODE) { throw "WebView2 version test compilation failed" }
Invoke-TestProgram "$root\WebView2Check.exe" $quiet

# Exercise both hashed Vite files and ordinary public assets in a real upgrade.
New-Item -ItemType Directory -Path "$source\wwwroot\assets" -Force | Out-Null
New-Item -ItemType Directory -Path "$source\retired-folder" | Out-Null
Set-Content "$source\retired-folder\data.txt" 'same content'
Set-Content "$source\wwwroot\assets\index-D7XP91.js" 'old'
Set-Content "$source\wwwroot\retired.txt" 'old'
Set-Content "$source\wwwroot\settings.json" '{}'
Set-Content "$source\wwwroot\current.txt" 'first'
Build-Installer '1.9.0'
$original = (Get-FileHash -LiteralPath "$root\Setup-1.9.0.exe").Hash
Remove-Item "$source\retired-folder" -Recurse
Remove-Item "$source\wwwroot\assets\index-D7XP91.js", "$source\wwwroot\retired.txt", "$source\wwwroot\settings.json"
Set-Content "$source\wwwroot\assets\index-N9RW21.js" 'new'
Set-Content "$source\wwwroot\current.txt" 'second'
Build-Installer '1.10.0'

Invoke-TestProgram "$root\Setup-1.9.0.exe" $installOptions
try {
    Assert-Content 'wwwroot\assets\index-D7XP91.js' 'old'
    Assert-Content 'wwwroot\retired.txt' 'old'
    Assert-Content 'wwwroot\current.txt' 'first'
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
    Set-Content "$install\wwwroot\assets\unrelated.js" 'user'
    Set-Content "$install\wwwroot\settings.json" '{"changed":true}'
    Set-Content "$root\user-settings.json" '{"saved":true}'

    # A retired directory replaced with a junction must never be traversed.
    Move-Item "$install\retired-folder" "$root\outside"
    New-Item -ItemType Junction -Path "$install\retired-folder" -Target "$root\outside" | Out-Null
    Invoke-TestProgram "$root\Setup-1.10.0.exe" $installOptions
    if (!(Test-Path "$root\outside\data.txt")) { throw 'Upgrade followed a junction' }
    if ((Test-Path "$install\wwwroot\assets\index-D7XP91.js") -or (Test-Path "$install\wwwroot\retired.txt")) {
        throw 'Upgrade left an obsolete payload file'
    }
    Assert-Content 'wwwroot\assets\index-N9RW21.js' 'new'
    Assert-Content 'wwwroot\current.txt' 'second'
    Assert-Content 'wwwroot\settings.json' '{"changed":true}'
    Assert-Content 'wwwroot\assets\unrelated.js' 'user'
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')

    # Inno returns 7 for a PrepareToInstall refusal. Exercise both the numeric
    # downgrade guard and an older installation without ownership information.
    $ownership = Get-ItemPropertyValue -LiteralPath $key -Name FrameFilesV1
    Invoke-TestProgram "$root\Setup-1.9.0.exe" $installOptions 7
    if ((Get-ItemPropertyValue -LiteralPath $key -Name DisplayVersion) -cne '1.10.0' -or
        (Get-ItemPropertyValue -LiteralPath $key -Name FrameFilesV1) -cne $ownership) {
        throw 'Refused downgrade changed the registered release'
    }
    Assert-Content 'wwwroot\current.txt' 'second'
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
    Remove-ItemProperty -LiteralPath $key -Name FrameFilesV1
    Invoke-TestProgram "$root\Setup-1.10.0.exe" $installOptions 7
    Assert-Content 'wwwroot\assets\unrelated.js' 'user'
} finally {
    if (Test-Path "$install\retired-folder") {
        $directory = Get-Item -LiteralPath "$install\retired-folder"
        if ($directory.LinkType -eq 'Junction') { $directory.Delete() }
    }
    Remove-TestInstallation
}
if ((Test-Path "$install\Minimal.exe") -or (Test-Path "$install\wwwroot\assets\index-N9RW21.js")) {
    throw "Payload remained after uninstall"
}
Assert-Content 'wwwroot\assets\unrelated.js' 'user'

# A missing ownership record requires uninstall and a clean install, even at the same version.
Invoke-TestProgram "$root\Setup-1.10.0.exe" $installOptions
try {
    if (!(Get-ItemPropertyValue -LiteralPath $key -Name FrameFilesV1)) { throw 'Reinstall did not record ownership' }
    Assert-Content 'wwwroot\assets\unrelated.js' 'user'
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
} finally {
    Remove-TestInstallation
}
if (Test-Path "$install\Minimal.exe") { throw "Reinstalled payload remained after uninstall" }
Assert-Content 'wwwroot\assets\unrelated.js' 'user'

# An intentional rollback uses the retained installer only after uninstalling the newer one.
if ((Get-FileHash -LiteralPath "$root\Setup-1.9.0.exe").Hash -cne $original) { throw 'Rollback installer changed' }
Invoke-TestProgram "$root\Setup-1.9.0.exe" $installOptions
try {
    if ((Get-ItemPropertyValue -LiteralPath $key -Name DisplayVersion) -cne '1.9.0' -or
        !(Get-ItemPropertyValue -LiteralPath $key -Name FrameFilesV1)) {
        throw 'Rollback did not register the previous release'
    }
    Assert-Content 'wwwroot\assets\index-D7XP91.js' 'old'
    Assert-Content 'wwwroot\current.txt' 'first'
    Assert-Content 'wwwroot\assets\unrelated.js' 'user'
    if (Test-Path "$install\wwwroot\assets\index-N9RW21.js") { throw 'Rollback mixed release assets' }
    Invoke-TestProgram "$install\Minimal.exe" @('--smoke')
} finally {
    Remove-TestInstallation
}
if (Test-Path "$install\Minimal.exe") { throw 'Rollback payload remained after uninstall' }
Assert-Content 'wwwroot\assets\unrelated.js' 'user'
if ((Get-Content -LiteralPath "$root\user-settings.json" -Raw).Trim() -cne '{"saved":true}') {
    throw 'Upgrade, rollback or removal changed external user data'
}
