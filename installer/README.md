# UCASE RouteFab - one installer

`RouteFab-Setup.iss` builds **`Output\UCASE-RouteFab-Setup-<version>.exe`**: a single setup for every supported CAD.
It detects the CADs on the PC and pre-ticks their add-ins; the user clicks Next, Install, done.

| Component   | What it installs                                                        | Needs            |
|-------------|-------------------------------------------------------------------------|------------------|
| solidworks  | `Program Files\RouteFab\SolidWorks\` (DLL + interop + icons), COM and add-in registry keys, load at startup | admin, SolidWorks closed |
| fusion      | `%APPDATA%\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab\`            | nothing (loads at next Fusion start) |
| odooconnector | `Program Files\RouteFab\OdooConnector\RouteFab.Connector.exe` + Start menu / desktop shortcut (Odoo Enterprise / Online: nest BOMs without the Odoo module) | nothing (ticked by default) |
| vault       | the vault inside the add-ins and the Connector (`HKLM\SOFTWARE\UCASE\RouteFab` "Vault")  | nothing |

One entry in Programs and Features ("UCASE RouteFab"), one uninstall. Re-running a newer setup upgrades
in place. The older single-CAD setups (LaserCAM-SolidWorks-Setup, LaserCAM-Fusion-Setup) are removed
automatically on first run.

## Upgrading from a version before 1.17 (named LaserCAM)

The setup moves what the earlier version left to the RouteFab names:

1. `Program Files\LaserCAM` - its own files (SolidWorks, OdooConnector, uninstaller) are removed; the new files go to
   `Program Files\RouteFab`. Only removed when it really holds our files.
2. Fusion: `AddIns\LaserCAM` is removed, the add-in is installed as `AddIns\RouteFab`.
3. SolidWorks: the COM name `LaserCAM.SolidWorks.AddIn` is removed, the add-in registers as `RouteFab.SolidWorks.AddIn`
   (same add-in id, so it stays switched on).
4. `%APPDATA%\LaserCAM` (settings, keys, logs) is renamed to `%APPDATA%\RouteFab`. Keys saved by the earlier version
   are still read.
5. `Documents\LaserCAM Vault` (the default working folder of the vault) is renamed to `Documents\RouteFab Vault`, unless
   the settings name that folder explicitly (then it stays where the user put it).

A folder that is in use at that moment (a file open) stays where it is; the add-ins and the Connector keep using it
(`AppFolders.cs`, `own_folder` in `RouteFab.py`) until a later setup moves it. Other Windows users on the same PC
keep their earlier folders the same way.

Detection: SolidWorks = `HKCR\SldWorks.Application` or `HKLM\SOFTWARE\SolidWorks\Licenses`;
Fusion = `%LOCALAPPDATA%\Autodesk\webdeploy\production` or the Fusion API folder. Nothing found = SolidWorks
ticked by default; the user can change the ticks.

## Build

1. `solidworks\addin\build.cmd` (needs the interop DLLs in `solidworks\addin\lib\`).
2. `odoo-connector\build.cmd`.
3. `ISCC.exe installer\RouteFab-Setup.iss` (Inno Setup 6: `winget install JRSoftware.InnoSetup`).

Branding (icon, wizard images) comes from `..\branding\` (generated from UCASE/Logo).

## Adding a CAD

Add a `[Components]` line, its `[Files]` lines with `Components: <name>`, a detection function in `[Code]` and
include it in `InitializeWizard`. Inventor would mirror the SolidWorks block (.NET add-in + COM keys);
FreeCAD mirrors Fusion (Python folder copy).

## Notes

- Fusion files go to the profile of the user running the setup. If an IT admin installs under another account,
  use the separate per-user `fusion\installer\RouteFab-Fusion.iss` setup for that user.
- Unsigned: SmartScreen shows "Unknown publisher" on first run. Sign the EXE (and the SolidWorks DLL) with a
  code-signing certificate before shipping to customers.

## Signed release (code signing)

Certificate: Certum "Open Source Code Signing in the Cloud" (SimplySign). Once per PC: install SimplySign Desktop,
connect it (code from the SimplySign phone app) - the certificate then shows up in the Windows certificate store.
Then build everything signed:

```
set ROUTEFAB_SIGN=1
solidworks\addin\build.cmd          (signs RouteFab.SolidWorks.dll)
odoo-connector\build.cmd            (signs RouteFab.Connector.exe)
installer\build-installer.cmd       (ISCC /DSIGN: signs the installer and the uninstaller)
```

`tools\sign.cmd` does the signing (SHA-256, Certum RFC3161 timestamp, so signatures outlive the certificate);
`tools\signtool\` holds signtool.exe from the nuget package Microsoft.Windows.SDK.BuildTools (not in git).
Without `ROUTEFAB_SIGN=1` every script builds unsigned, as before.
