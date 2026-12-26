{ Share the runtime floor with the native host. ICoreWebView2_22 was
  introduced in the stable SDK 1.0.2365.46 for WebView2 122.0.2365.46. }
#include "..\..\native\webview2-minimum.h"

function RuntimeSupported(const Version: String): Boolean;
var
  Installed, Minimum: Int64;
begin
  { StrToVersion pads short inputs and ignores extra fields. Require an
    exact four-part registry version before comparing numeric components. }
  Result := StrToVersion(Version, Installed)
    and (VersionToStr(Installed) = Version)
    and StrToVersion('{#FRAME_WEBVIEW2_MINIMUM}', Minimum)
    and (ComparePackedVersion(Installed, Minimum) >= 0);
end;
