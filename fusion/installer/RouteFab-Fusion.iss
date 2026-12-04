; RouteFab Fusion 360 add-in installer (Inno Setup 6). Per user, no admin rights.
; Build: ISCC.exe RouteFab-Fusion.iss  ->  Output\RouteFab-Fusion-Setup-<version>.exe
; Copies the add-in folder to %APPDATA%\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab.
; Fusion loads it at the next start (manifest: runOnStartup = true).

#define AppName "RouteFab for Fusion 360"
#define AppVersion "1.0.1"
#define Publisher "UCASE MB"
#define AppUrl "https://laser.ucase.eu"

[Setup]
AppId={{A3D9E6F2-7B14-4C58-9E0A-2F6B8D1C4E72}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
DefaultDirName={userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab
DisableDirPage=yes
; the folder of an earlier install (AddIns\LaserCAM before 1.17) is not reused: Fusion needs the folder named as the add-in
UsePreviousAppDir=no
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=RouteFab-Fusion-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\resources\ucase.ico
SetupIconFile=..\..\branding\ucase.ico
WizardImageFile=..\..\branding\wizard-large.bmp
WizardSmallImageFile=..\..\branding\wizard-small.bmp
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
; versions before 1.17 were installed as AddIns\LaserCAM (the add-in files only): removed, so Fusion does not load two add-ins
Type: filesandordirs; Name: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\LaserCAM"

[Files]
Source: "..\RouteFab\RouteFab.py"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\RouteFab\lcvault.py"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\RouteFab\vault.html"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\RouteFab\RouteFab.manifest"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\RouteFab\resources\*"; DestDir: "{app}\resources"; Flags: ignoreversion recursesubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Code]
function IsFusionRunning(): Boolean;
begin
  Result := FindWindowByClassName('Fusion360MainWindowClass') <> 0;
  if not Result then Result := FindWindowByWindowName('Autodesk Fusion') <> 0;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if IsFusionRunning() then
    MsgBox('Fusion is running. The add-in will be loaded the next time Fusion starts (or run it now from Utilities - ADD-INS).', mbInformation, MB_OK);
end;
