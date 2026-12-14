; UCASE RouteFab - ONE installer for every supported CAD (Inno Setup 6).
; Build: ISCC.exe RouteFab-Setup.iss  ->  Output\UCASE-RouteFab-Setup-<version>.exe
; Components (ticked automatically when the CAD is detected on the PC):
;   solidworks  - SolidWorks add-in (2016+): Program Files\RouteFab\SolidWorks + COM/add-in registry keys (no RegAsm run)
;   fusion      - Fusion 360 add-in: %APPDATA%\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab
;   odooconnector - the Connector (desktop program)
;   vault       - the vault (documents with revisions, owners, projects) inside the add-ins and the Connector. A part
;                 of its own: left out, nothing of the vault is shown anywhere. The choice is written
;                 to HKLM\SOFTWARE\UCASE\RouteFab "Vault" (1 / 0), read by VaultFeature.cs; the Fusion add-in goes by
;                 its file lcvault.py being there.
; Add a new CAD = new component + its files + (if needed) its [Run] line.
;
; Versions before 1.17 were named LaserCAM. An upgrade moves what they left to the RouteFab names: Program Files\LaserCAM
; (its own files only), the Fusion add-in folder AddIns\LaserCAM, %APPDATA%\LaserCAM (settings, logs) and
; Documents\LaserCAM Vault (the default working folder of the vault). What cannot be moved at that moment (a file in
; use) stays, and the add-ins keep using it (AppFolders.cs, own_folder in RouteFab.py) until a later setup moves it.

#define AppName "UCASE RouteFab"
#define AppVersion "1.19.5"
#define Publisher "UCASE MB"
#define AppUrl "https://laser.ucase.eu"
#define SwDll "RouteFab.SolidWorks.dll"
#define SwAsmVersion "1.14.5.0"   ; MUST match solidworks/addin/src/AssemblyInfo.cs (AssemblyVersion)
#define SwGuid "{{8D4C1C8E-5B1A-4E2F-9C3B-7A6E2F1D0B44}"

[Setup]
AppId={{E2C4A7B9-5D13-4F8E-A6B0-7C1D9E3F5A24}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
; Always Program Files\RouteFab, an upgrade too: the folder of an install made before 1.17 (Program Files\LaserCAM) is
; not reused; its files are removed ([InstallDelete]).
DefaultDirName={autopf}\RouteFab
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=UCASE-RouteFab-Setup-{#AppVersion}
; zip + no solid archive: a solid LZMA blob looks like packed/obfuscated code to antivirus heuristics.
; Plain deflate reads as an ordinary installer.
Compression=lzma2
SolidCompression=yes
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#Publisher}
VersionInfoProductName=UCASE RouteFab
VersionInfoDescription=UCASE RouteFab setup (CAD add-ins, Connector)
VersionInfoCopyright=UCASE MB
VersionInfoProductVersion={#AppVersion}
AppContact=info@ucase.eu
AppComments=UCASE RouteFab: add-ins for SolidWorks and Fusion 360, the Connector (Odoo), the vault (optional)
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\ucase.ico
SetupIconFile=..\branding\ucase.ico
WizardImageFile=..\branding\wizard-large.bmp
WizardSmallImageFile=..\branding\wizard-small.bmp
WizardStyle=modern
CloseApplications=no
SetupLogging=yes
#ifdef SIGN
; Signed build: ISCC /DSIGN "/Sroutefab=<tools\sign.cmd> $f" - signs the installer and the uninstaller (see build-installer.cmd)
SignTool=routefab
SignedUninstaller=yes
#endif
UsedUserAreasWarning=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Types]
Name: "custom"; Description: "Choose what to install"; Flags: iscustom

[Components]
Name: "solidworks"; Description: "SolidWorks add-in (2016 and newer)"; Types: custom; Flags: checkablealone
Name: "fusion"; Description: "Fusion 360 add-in"; Types: custom; Flags: checkablealone
Name: "odooconnector"; Description: "Connector - Odoo bills of materials to nesting (Odoo Enterprise / Online, no module)"; Types: custom; Flags: checkablealone
Name: "vault"; Description: "Vault - documents with revisions, owners and projects, in a shared folder (inside the add-ins; administered in the Connector)"; Flags: checkablealone

[Files]
Source: "..\branding\ucase.ico"; DestDir: "{app}"; Flags: ignoreversion
; --- SolidWorks ---
Source: "..\solidworks\addin\bin\{#SwDll}"; DestDir: "{app}\SolidWorks"; Components: solidworks; Flags: ignoreversion
Source: "..\solidworks\addin\bin\SolidWorks.Interop.*.dll"; DestDir: "{app}\SolidWorks"; Components: solidworks; Flags: ignoreversion
Source: "..\solidworks\addin\bin\icons\*"; DestDir: "{app}\SolidWorks\icons"; Components: solidworks; Flags: ignoreversion
Source: "..\solidworks\addin\README.md"; DestDir: "{app}\SolidWorks"; Components: solidworks; Flags: ignoreversion
; --- Odoo Connector (desktop app) ---
Source: "..\odoo-connector\bin\RouteFab.Connector.exe"; DestDir: "{app}\OdooConnector"; Components: odooconnector; Flags: ignoreversion
Source: "..\odoo-connector\README.md"; DestDir: "{app}\OdooConnector"; Components: odooconnector; Flags: ignoreversion
; the local 3D view of STEP files in the "Vault documents" window (opened from disk, nothing is sent anywhere)
Source: "..\odoo-connector\viewer\*"; DestDir: "{app}\OdooConnector\viewer"; Components: odooconnector; Flags: ignoreversion recursesubdirs
; the control that draws that 3D view inside the Connector's own window (Microsoft Edge WebView2 SDK, with its licence)
Source: "..\odoo-connector\lib\webview2\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}\OdooConnector"; Components: odooconnector; Flags: ignoreversion
Source: "..\odoo-connector\lib\webview2\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}\OdooConnector"; Components: odooconnector; Flags: ignoreversion
Source: "..\odoo-connector\lib\webview2\x64\WebView2Loader.dll"; DestDir: "{app}\OdooConnector\webview2\x64"; Components: odooconnector; Flags: ignoreversion
Source: "..\odoo-connector\lib\webview2\x86\WebView2Loader.dll"; DestDir: "{app}\OdooConnector\webview2\x86"; Components: odooconnector; Flags: ignoreversion
Source: "..\odoo-connector\lib\webview2\LICENSE.txt"; DestDir: "{app}\OdooConnector\webview2"; Components: odooconnector; Flags: ignoreversion
Source: "..\odoo-connector\lib\webview2\NOTICE.txt"; DestDir: "{app}\OdooConnector\webview2"; Components: odooconnector; Flags: ignoreversion
; --- Fusion 360 (per-user add-in folder) ---
Source: "..\fusion\RouteFab\RouteFab.py"; DestDir: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab"; Components: fusion; Flags: ignoreversion
Source: "..\fusion\RouteFab\lcvault.py"; DestDir: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab"; Components: fusion and vault; Flags: ignoreversion
Source: "..\fusion\RouteFab\vault.html"; DestDir: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab"; Components: fusion and vault; Flags: ignoreversion
Source: "..\fusion\RouteFab\RouteFab.manifest"; DestDir: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab"; Components: fusion; Flags: ignoreversion
Source: "..\fusion\RouteFab\resources\*"; DestDir: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab\resources"; Components: fusion; Flags: ignoreversion recursesubdirs
Source: "..\fusion\README.md"; DestDir: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab"; Components: fusion; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\UCASE RouteFab Connector"; Filename: "{app}\OdooConnector\RouteFab.Connector.exe"; Components: odooconnector
Name: "{autodesktop}\UCASE RouteFab Connector"; Filename: "{app}\OdooConnector\RouteFab.Connector.exe"; Components: odooconnector; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut for the Connector"; Components: odooconnector

[Registry]
; --- the vault: installed or left out (read by VaultFeature.cs in the SolidWorks add-in and in the Connector) ---
Root: HKLM; Subkey: "SOFTWARE\UCASE\RouteFab"; ValueType: dword; ValueName: "Vault"; ValueData: 1; Components: vault; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKLM; Subkey: "SOFTWARE\UCASE\RouteFab"; ValueType: dword; ValueName: "Vault"; ValueData: 0; Components: not vault; Flags: uninsdeletevalue uninsdeletekeyifempty
; the COM name of versions before 1.17
Root: HKCR; Subkey: "LaserCAM.SolidWorks.AddIn"; Flags: deletekey dontcreatekey
; --- SolidWorks add-in COM registration, written directly (no RegAsm.exe run: executing a system exe with
;     /codebase from an installer is a classic heuristic trigger). Same keys RegAsm writes. ---
Root: HKCR; Subkey: "CLSID\{#SwGuid}"; ValueType: string; ValueName: ""; ValueData: "RouteFab.SolidWorks.AddIn"; Components: solidworks; Flags: uninsdeletekey
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32"; ValueType: string; ValueName: ""; ValueData: "mscoree.dll"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Both"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32"; ValueType: string; ValueName: "Class"; ValueData: "RouteFab.SolidWorks.AddIn"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32"; ValueType: string; ValueName: "Assembly"; ValueData: "RouteFab.SolidWorks, Version={#SwAsmVersion}, Culture=neutral, PublicKeyToken=null"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32"; ValueType: string; ValueName: "RuntimeVersion"; ValueData: "v4.0.30319"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32"; ValueType: string; ValueName: "CodeBase"; ValueData: "file:///{app}\SolidWorks\{#SwDll}"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32\{#SwAsmVersion}"; ValueType: string; ValueName: "Class"; ValueData: "RouteFab.SolidWorks.AddIn"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32\{#SwAsmVersion}"; ValueType: string; ValueName: "Assembly"; ValueData: "RouteFab.SolidWorks, Version={#SwAsmVersion}, Culture=neutral, PublicKeyToken=null"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32\{#SwAsmVersion}"; ValueType: string; ValueName: "RuntimeVersion"; ValueData: "v4.0.30319"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\InprocServer32\{#SwAsmVersion}"; ValueType: string; ValueName: "CodeBase"; ValueData: "file:///{app}\SolidWorks\{#SwDll}"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\ProgId"; ValueType: string; ValueName: ""; ValueData: "RouteFab.SolidWorks.AddIn"; Components: solidworks
Root: HKCR; Subkey: "CLSID\{#SwGuid}\Implemented Categories\{{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}"; ValueType: none; Components: solidworks
Root: HKCR; Subkey: "RouteFab.SolidWorks.AddIn"; ValueType: string; ValueName: ""; ValueData: "RouteFab.SolidWorks.AddIn"; Components: solidworks; Flags: uninsdeletekey
Root: HKCR; Subkey: "RouteFab.SolidWorks.AddIn\CLSID"; ValueType: string; ValueName: ""; ValueData: "{#SwGuid}"; Components: solidworks
Root: HKLM; Subkey: "SOFTWARE\SolidWorks\Addins\{#SwGuid}"; ValueType: dword; ValueName: ""; ValueData: 1; Components: solidworks; Flags: uninsdeletekey
Root: HKLM; Subkey: "SOFTWARE\SolidWorks\Addins\{#SwGuid}"; ValueType: string; ValueName: "Title"; ValueData: "RouteFab"; Components: solidworks
Root: HKLM; Subkey: "SOFTWARE\SolidWorks\Addins\{#SwGuid}"; ValueType: string; ValueName: "Description"; ValueData: "UCASE RouteFab: from the CAD model to nesting and Odoo; the vault"; Components: solidworks
Root: HKCU; Subkey: "Software\SolidWorks\AddInsStartup\{#SwGuid}"; ValueType: dword; ValueName: ""; ValueData: 1; Components: solidworks; Flags: uninsdeletekey

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\LaserCAM"

[InstallDelete]
; the vault left out of a setup that had it before: its Fusion files go (the add-in goes by lcvault.py being there)
Type: files; Name: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab\lcvault.py"; Components: fusion and not vault
Type: files; Name: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab\vault.html"; Components: fusion and not vault
; versions before 1.17: the Fusion add-in folder and the program folder (its own files only)
Type: filesandordirs; Name: "{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\LaserCAM"; Components: fusion; Check: OldFusionAddinIsOurs
Type: filesandordirs; Name: "{autopf}\LaserCAM\SolidWorks"; Check: OldProgramFolderIsOurs
Type: filesandordirs; Name: "{autopf}\LaserCAM\OdooConnector"; Check: OldProgramFolderIsOurs
Type: files; Name: "{autopf}\LaserCAM\ucase.ico"; Check: OldProgramFolderIsOurs
Type: files; Name: "{autopf}\LaserCAM\unins*.*"; Check: OldProgramFolderIsOurs
Type: dirifempty; Name: "{autopf}\LaserCAM"
; the shortcuts under the name the Connector had earlier
Type: files; Name: "{autoprograms}\LaserCAM Odoo Connector.lnk"
Type: files; Name: "{autodesktop}\LaserCAM Odoo Connector.lnk"

[Code]
function SolidWorksInstalled(): Boolean;
begin
  // SolidWorks registers its automation server class under HKCR; present for every version.
  Result := RegKeyExists(HKEY_CLASSES_ROOT, 'SldWorks.Application') or RegKeyExists(HKEY_LOCAL_MACHINE, 'SOFTWARE\SolidWorks\Licenses');
end;

function FusionInstalled(): Boolean;
begin
  Result := DirExists(ExpandConstant('{localappdata}\Autodesk\webdeploy\production')) or
            DirExists(ExpandConstant('{userappdata}\Autodesk\Autodesk Fusion 360'));
end;

function IsSolidWorksRunning(): Boolean;
begin
  Result := (FindWindowByClassName('SldWorks_MainFrame') <> 0) or (FindWindowByWindowName('SOLIDWORKS') <> 0);
end;

// Is the vault's folder set in that settings file of an add-in?
function SettingsNameVault(const FileName: String): Boolean;
var
  raw: AnsiString;
  s: String;
  p: Integer;
begin
  Result := False;
  if not FileExists(FileName) then Exit;
  if not LoadStringFromFile(FileName, raw) then Exit;
  s := String(raw);
  p := Pos('"PDM_VAULT"', s);
  if p = 0 then Exit;
  p := p + Length('"PDM_VAULT"');
  while (p <= Length(s)) and ((s[p] = ' ') or (s[p] = ':')) do p := p + 1;
  Result := (p < Length(s)) and (s[p] = '"') and (s[p + 1] <> '"');
end;

// The vault is ticked for someone who has it: an earlier setup installed it, or (a setup from before the vault was a
// part of its own) an add-in on this PC has a vault folder set. An earlier setup that left it out keeps it out.
function VaultWanted(): Boolean;
var
  v: Cardinal;
begin
  if RegQueryDWordValue(HKLM, 'SOFTWARE\UCASE\RouteFab', 'Vault', v) then
  begin
    Result := v <> 0;
    Exit;
  end;
  Result := SettingsNameVault(ExpandConstant('{userappdata}\RouteFab\solidworks-settings.json'))
         or SettingsNameVault(ExpandConstant('{userappdata}\RouteFab\fusion-settings.json'))
         or SettingsNameVault(ExpandConstant('{userappdata}\LaserCAM\solidworks-settings.json'))
         or SettingsNameVault(ExpandConstant('{userappdata}\LaserCAM\fusion-settings.json'));
end;

procedure InitializeWizard();
var
  sel: String;
begin
  // Tick the add-ins for the CADs found on this PC; the user can still change the selection.
  sel := '';
  if SolidWorksInstalled() then sel := 'solidworks';
  if FusionInstalled() then begin if sel <> '' then sel := sel + ','; sel := sel + 'fusion'; end;
  // Odoo Connector is useful on every PC with Odoo access - ticked by default.
  if sel <> '' then sel := sel + ',';
  sel := sel + 'odooconnector';
  if VaultWanted() then sel := sel + ',vault' else sel := sel + ',!vault';
  WizardSelectComponents(sel);
end;

// ---- versions before 1.17 (named LaserCAM) ----

// Program Files\LaserCAM is removed only when it holds what our setup put there.
function OldProgramFolderIsOurs(): Boolean;
begin
  Result := FileExists(ExpandConstant('{autopf}\LaserCAM\SolidWorks\LaserCAM.SolidWorks.dll'))
         or FileExists(ExpandConstant('{autopf}\LaserCAM\OdooConnector\LaserCAM.OdooConnector.exe'));
end;

function OldFusionAddinIsOurs(): Boolean;
begin
  Result := FileExists(ExpandConstant('{userappdata}\Autodesk\Autodesk Fusion 360\API\AddIns\LaserCAM\LaserCAM.manifest'));
end;

// Does the file mention Text (a settings file naming a folder)?
function FileMentions(const FileName, Text: String): Boolean;
var
  raw: AnsiString;
begin
  Result := FileExists(FileName) and LoadStringFromFile(FileName, raw) and (Pos(Text, String(raw)) > 0);
end;

// OldDir -> NewDir, when only the old one is there. In use (a file open): it stays, nothing breaks.
procedure MoveOldFolder(const OldDir, NewDir: String);
begin
  if DirExists(OldDir) and not DirExists(NewDir) then
    if RenameFile(OldDir, NewDir) then Log('Moved ' + OldDir + ' to ' + NewDir)
    else Log('Could not move ' + OldDir + ' (in use?); the add-ins keep using it');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  data, docs: String;
begin
  if CurStep <> ssInstall then Exit;
  MoveOldFolder(ExpandConstant('{userappdata}\LaserCAM'), ExpandConstant('{userappdata}\RouteFab'));
  // The default working folder of the vault. A folder the user named in the settings is left where it is.
  data := ExpandConstant('{userappdata}\RouteFab');
  if not DirExists(data) then data := ExpandConstant('{userappdata}\LaserCAM');
  docs := ExpandConstant('{userdocs}');
  if not FileMentions(data + '\solidworks-settings.json', 'LaserCAM Vault')
     and not FileMentions(data + '\fusion-settings.json', 'LaserCAM Vault') then
    MoveOldFolder(docs + '\LaserCAM Vault', docs + '\RouteFab Vault');
end;

// The earlier single-CAD installers (LaserCAM-SolidWorks-Setup / LaserCAM-Fusion-Setup) registered the same
// add-ins under other AppIds. Remove them silently first so there is one entry and one add-in path.
procedure RemoveOldInstaller(const AppIdKey: String);
var
  uninst: String;
  rc: Integer;
begin
  if not RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + AppIdKey + '_is1', 'UninstallString', uninst) then
    if not RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + AppIdKey + '_is1', 'UninstallString', uninst) then
      Exit;
  uninst := RemoveQuotes(uninst);
  if FileExists(uninst) then
    Exec(uninst, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, rc);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  RemoveOldInstaller('{5C7E2B1A-9F3D-4A6B-8C2E-1D0F4B7A9E31}');   // LaserCAM for SolidWorks 1.0.x
  RemoveOldInstaller('{A3D9E6F2-7B14-4C58-9E0A-2F6B8D1C4E72}');   // LaserCAM for Fusion 360 1.0.x
  if not IsDotNetInstalled(net452, 0) then
  begin
    MsgBox('Microsoft .NET Framework 4.5.2 or newer is required for the SolidWorks add-in. Install it from Windows Update and run this setup again.', mbError, MB_OK);
    Result := False;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectComponents) and WizardIsComponentSelected('solidworks') then
  begin
    while IsSolidWorksRunning() do
    begin
      if MsgBox('SolidWorks is running. Close it and click Retry.', mbError, MB_RETRYCANCEL) = IDCANCEL then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  while IsSolidWorksRunning() do
  begin
    if MsgBox('SolidWorks is running. Close it and click Retry.', mbError, MB_RETRYCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;
