#ifndef PublishDir
  #error PublishDir must point to the self-contained publish directory
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist"
#endif
#ifndef VCRedist
  #error VCRedist must point to Microsoft's signed x64 runtime installer
#endif

[Setup]
AppId={{4F80B912-B1F7-49DC-B772-FB78DC20EB42}
AppName=RetroHub
AppVersion=1.0.0
AppPublisher=RetroHub
DefaultDirName={localappdata}\Programs\RetroHub
DefaultGroupName=RetroHub
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=RetroHub-Setup-x64
SetupIconFile={#PublishDir}\appicon.ico
UninstallDisplayIcon={app}\RetroHub.App.exe
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no
AppMutex=RetroHub.App

[Tasks]
Name: "startup"; Description: "Start RetroHub in the background when I sign in"; Flags: checkedonce
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.dbg,*.debug,xemu_runtime.built.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#VCRedist}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsVCRuntime

[InstallDelete]
Type: files; Name: "{app}\xemu_runtime.built.dll"

[Icons]
Name: "{autoprograms}\RetroHub"; Filename: "{app}\RetroHub.App.exe"; Check: not WizardNoIcons
Name: "{autodesktop}\RetroHub"; Filename: "{app}\RetroHub.App.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "RetroHub"; ValueData: """{app}\RetroHub.App.exe"" --background"; Flags: uninsdeletevalue; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "RetroHub"; Flags: deletevalue; Tasks: not startup

[Run]
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /passive /norestart"; StatusMsg: "Installing Microsoft Visual C++ runtime..."; Flags: waituntilterminated; Check: NeedsVCRuntime
Filename: "{app}\RetroHub.App.exe"; Description: "Launch RetroHub"; Flags: nowait postinstall skipifsilent

[Code]
function NeedsVCRuntime: Boolean;
var
  Version: String;
  PackedVersion: Int64;
begin
  Result := True;
  if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Version', Version) then
  begin
    if (Length(Version) > 0) and (Version[1] = 'v') then Delete(Version, 1, 1);
    if StrToVersion(Version, PackedVersion) then
      Result := ComparePackedVersion(PackedVersion, PackVersionComponents(14, 44, 0, 0)) < 0;
  end;
end;
