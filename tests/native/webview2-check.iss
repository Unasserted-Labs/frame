; Exercise the production predicate without changing either registry hive.
[Setup]
AppName=FRAME runtime check
AppVersion=1
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputBaseFilename=WebView2Check

[Code]
#include "..\..\eng\release\webview2.iss"

function InitializeSetup(): Boolean;
begin
  Result := not RuntimeSupported('')
    and not RuntimeSupported('0.0.0.0')
    and not RuntimeSupported('99.0.9999.99')
    and not RuntimeSupported('122.0.2365.45')
    and not RuntimeSupported('123.0.0')
    and not RuntimeSupported('123.0.0.0.1')
    and not RuntimeSupported('123.invalid.0.0')
    and not RuntimeSupported('999999.0.0.0')
    and RuntimeSupported('122.0.2365.46')
    and RuntimeSupported('122.0.2365.100')
    and RuntimeSupported('123.0.0.0');
end;
