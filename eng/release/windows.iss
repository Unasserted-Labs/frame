; Compile with Inno Setup 6.4+ and a clean, self-contained win-x64 publish.
; Supply /DProductName=... /DProductVersion=... /DProductId=... /DExecutable=...
; /DPublishDir=... /O... as shown in docs/release.md.
[Setup]
AppId={#ProductId}
AppName={#ProductName}
AppVersion={#ProductVersion}
DefaultDirName={localappdata}\Programs\{#ProductId}
OutputBaseFilename={#Executable}-Setup
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
UninstallDisplayIcon={app}\{#Executable}.exe
WizardStyle=modern
#ifdef SignRelease
SignTool=release
SignedUninstaller=yes
#endif

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#ProductName}"; Filename: "{app}\{#Executable}.exe"

[Code]
function RuntimeInstalled(Root: Integer): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(Root,
    'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
    and (Version <> '') and (Version <> '0.0.0.0');
end;

function InitializeSetup(): Boolean;
begin
  Result := RuntimeInstalled(HKLM32) or RuntimeInstalled(HKCU);
  if not Result then
    SuppressibleMsgBox('Install Microsoft Edge WebView2 Evergreen Runtime from https://developer.microsoft.com/microsoft-edge/webview2/ then run setup again.', mbError, MB_OK, IDOK);
end;
