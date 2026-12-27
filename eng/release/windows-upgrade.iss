{ Keep ownership with this user's Inno uninstall entry. Never infer it from
  a folder name, extension or bundle naming convention. }
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#ProductId}_is1';
  ManifestValue = 'FrameFilesV1';
  DigestLength = 64;
var
  InstallRoot, PreviousManifest: String;
  InstalledPaths, Manifest: TStringList;
  CleanupFailed: Boolean;

function ProductVersionValid(const Value: String; var Number: Int64): Boolean;
begin
  Result := StrToVersion(Value, Number) and
    ((VersionToStr(Number) = Value + '.0') or (VersionToStr(Number) = Value));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Version: String;
  Previous, Incoming: Int64;
begin
  InstallRoot := AddBackslash(ExpandConstant('{app}'));
  PreviousManifest := '';
  Result := 'ProductVersion must have three or four numeric components.';
  if not ProductVersionValid('{#ProductVersion}', Incoming) then Exit;

  Result := '';
  if not RegKeyExists(HKCU, UninstallKey) and
     not FileExists(InstallRoot + '{#Executable}.exe') then Exit;

  Result := 'Uninstall the existing application before installing here. Setup cannot verify ownership of the previous installation in this folder.';
  if not RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Version) then Exit;
  if not ProductVersionValid(Version, Previous) then Exit;
  if not RegQueryStringValue(HKCU, UninstallKey, ManifestValue, PreviousManifest) then Exit;
  if CompareText(Copy(PreviousManifest, 1, Length(InstallRoot) + 2), InstallRoot + #13#10) <> 0 then Exit;

  Result := '';
  if ComparePackedVersion(Incoming, Previous) < 0 then
    Result := 'A newer version is installed. Uninstall it before downgrading.';
end;

procedure TrackInstalledFile;
var
  Destination, Relative: String;
begin
  Destination := ExpandConstant(CurrentFileName);
  if CompareText(Copy(Destination, 1, Length(InstallRoot)), InstallRoot) <> 0 then
    RaiseException('Unexpected payload destination: ' + Destination);
  Relative := Copy(Destination, Length(InstallRoot) + 1, Length(Destination));
  InstalledPaths.Add(Relative);
  Manifest.Add(GetSHA256OfFile(Destination) + '|' + Relative);
end;

{ Treat old registry data as untrusted. Check every component so a junction,
  symlink or parent reference cannot redirect cleanup outside the application. }
function IsRegularPayload(const Relative: String): Boolean;
var
  Path: String;
  Entry: TFindRec;
begin
  Result := False;
  Path := InstallRoot + Relative;
  if (Pos(':', Relative) <> 0) or (ExpandFileName(Path) <> Path) or
     not FileExists(Path) then Exit;
  while Length(Path) > Length(InstallRoot) do begin
    if not FindFirst(Path, Entry) then Exit;
    FindClose(Entry);
    if ((Entry.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0) or
       (Entry.Name <> ExtractFileName(Path)) then Exit;
    Path := ExtractFileDir(Path);
  end;
  Result := True;
end;

procedure RetireOldFile(const RecordText: String);
var
  Relative: String;
begin
  if Pos('|', RecordText) <> DigestLength + 1 then Exit;
  Relative := Copy(RecordText, DigestLength + 2, Length(RecordText));
  if InstalledPaths.IndexOf(Relative) >= 0 then Exit;
  try
    if not IsRegularPayload(Relative) then Exit;
    if GetSHA256OfFile(InstallRoot + Relative) <> Copy(RecordText, 1, DigestLength) then Exit;
    if DeleteFile(InstallRoot + Relative) then Exit;
  except
    Log(GetExceptionMessage);
  end;
  Log('Unable to remove obsolete file: ' + Relative);
  Manifest.Add(RecordText);  { Retry on repair or next upgrade. }
  CleanupFailed := True;
end;

procedure RetireOldFiles;
var
  Old: TStringList;
  I: Integer;
begin
  Old := TStringList.Create;
  try
    Old.Text := PreviousManifest;
    InstalledPaths.Sorted := True;
    for I := 1 to Old.Count - 1 do
      RetireOldFile(Old.Strings[I]);
  finally
    Old.Free;
  end;
end;

procedure DeinitializeSetup;
begin
  if Manifest <> nil then Manifest.Free;
  if InstalledPaths <> nil then InstalledPaths.Free;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then begin
    InstalledPaths := TStringList.Create;
    Manifest := TStringList.Create;
    Manifest.Add(InstallRoot);
  end else if CurStep = ssPostInstall then begin
    RetireOldFiles;
    if not RegWriteStringValue(HKCU, UninstallKey, ManifestValue, Manifest.Text) then begin
      CleanupFailed := True;
      SuppressibleMsgBox('Setup could not save the record of installed files. Back up local changes, uninstall this copy, then install again.', mbError, MB_OK, IDOK);
    end else if CleanupFailed then
      SuppressibleMsgBox('Setup could not complete file cleanup. Close the application and run setup again.', mbError, MB_OK, IDOK);
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if CleanupFailed then Result := 10 else Result := 0;
end;
