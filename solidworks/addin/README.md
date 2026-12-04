# RouteFab SolidWorks add-in

The same flow as the `ExportToOdoo.bas` macro, packaged as a real SolidWorks add-in:
a **RouteFab** tab in the CommandManager (part documents) and a **RouteFab** menu with two buttons:

- **Send to RouteFab** - reads the Odoo number (custom property `Number`), finds or creates the Odoo product,
  takes material / thickness / sheet from the product's BOM sheet line (or the template product's),
  exports the flat pattern DXF, creates a RouteFab job and opens it in the browser. "Save to Odoo" in
  RouteFab writes weight, DXF, BOM sheet quantity, work center "Laser <code>" and the laser operation.
- **Settings...** - keys, Odoo address, defaults. Stored in `%APPDATA%\RouteFab\solidworks-settings.json`
  (never in the code). Keys are masked in the dialog.

Works on **SolidWorks 2016 and newer** (64-bit): it is compiled against the 2016 interop assemblies, which ship
next to the add-in DLL (SolidWorks.Interop.*.dll are redistributable), so the same build loads in any later version.
Do NOT embed the interop types (/link): SolidWorks then fails to load the add-in with "Specified cast is not valid". Requires .NET Framework 4.5.2+
(present on every supported Windows).

## Folder

```
addin/
  src/          C# sources (AddIn.cs, Exporter.cs, Http.cs, Settings.cs, SettingsForm.cs)
  icons/        toolbar bitmaps (16/24 px strips, RGB 192,192,192 = transparent)
  lib/          SolidWorks.Interop.*.dll - copy from your SolidWorks (see Build)
  bin/          build output: RouteFab.SolidWorks.dll + SolidWorks.Interop.*.dll + icons/
  build.cmd     compile with the C# compiler that ships with Windows (no Visual Studio needed)
  install.cmd   register the add-in (run as Administrator)
  uninstall.cmd unregister
```

## Build

1. On a PC with SolidWorks installed, copy these three files into `lib\`:
   `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist\SolidWorks.Interop.sldworks.dll`,
   `...\SolidWorks.Interop.swconst.dll`, `...\SolidWorks.Interop.swpublished.dll`.
   Use the **oldest** SolidWorks version you want to support (2016). The DLLs are only needed to compile.
2. Double-click `build.cmd`. Output: `bin\RouteFab.SolidWorks.dll`.

Visual Studio users: create a Class Library (.NET Framework 4.5.2), add `src\*.cs`, reference the three
interop DLLs with *Embed Interop Types = False* (Copy Local = True), plus System.Windows.Forms, System.Drawing,
System.Web.Extensions. Register for COM interop is NOT needed (install.cmd does it with RegAsm).

## Install (every user PC) - one file

Preferred: the combined **`installer\Output\UCASE-RouteFab-Setup-<version>.exe`** in the repo root `installer\`
folder (SolidWorks + Fusion in one setup, auto-detects the CADs; see `installer\README.md`). The SolidWorks-only
setup below still works.


Run **`installer\Output\RouteFab-SolidWorks-Setup-<version>.exe`** (close SolidWorks first, it checks).
It copies the add-in to `C:\Program Files\RouteFab\SolidWorks`, registers it (RegAsm + SolidWorks add-in keys,
load at startup) and adds "RouteFab for SolidWorks" to Programs and Features for uninstall. Then start
SolidWorks, open a sheet metal part, click **Send to RouteFab**: the first click opens the Settings dialog and asks
for the RouteFab key (LC_PID, LC_KEY) and the Odoo API key once. Done.

Build the installer: install Inno Setup 6 (`winget install JRSoftware.InnoSetup`), run `build.cmd`, then
`ISCC.exe installer\RouteFab-SolidWorks.iss`. Output in `installer\Output\`. For customers sign the EXE and
the DLL with a code-signing certificate, otherwise SmartScreen shows "Unknown publisher" on first run.

## Manual install (without the installer)

1. Close SolidWorks. Copy the whole `addin` folder (at least `bin\`, `install.cmd`, `uninstall.cmd`)
   to a permanent place, e.g. `C:\Program Files\RouteFab\SolidWorks\`.
2. Right-click `install.cmd` - **Run as administrator**. It runs `RegAsm /codebase` and writes the
   SolidWorks add-in registry keys (`HKLM\SOFTWARE\SolidWorks\Addins\{GUID}` and the per-user startup key).
3. Start SolidWorks: Tools - Add-Ins - **RouteFab** is listed and checked (Start Up too).
4. RouteFab tab - **Settings...**: fill in `LC_PID`, `LC_KEY` (RouteFab contact id + key),
   `ODOO_URL`, `ODOO_API_KEY` (Odoo - My Profile - Account Security - New API Key), `ODOO_DB` only
   for self-hosted Odoo. Save.

Remove: close SolidWorks, run `uninstall.cmd` as administrator, delete the folder.

## Use

Open the sheet metal part. Make sure the custom property **Number** holds the Odoo Internal Reference
(the add-in asks for it and writes it into the part if missing). Click **Send to RouteFab**.

**Read data...** (parts and assemblies) saves what SolidWorks knows exactly into a JSON file you choose: Hole Wizard
holes (thread or plain hole, size, tap drill, countersink / counterbore, hole count), cosmetic threads, sheet metal
thickness and K-factor, every bend (edge flange, sketched bend, jog, flat-pattern bends), weld beads, cut-list
properties, custom properties, configurations, material, mass and, for an assembly, the component tree with each
referenced part. Nothing is guessed from geometry. Raw API units: metres and radians. Source: `src/Inspector.cs`.

Without Odoo (RouteFab only), two ways. (1) Odoo is set up, but this part should go to RouteFab only: in
the Send dialog choose **Send to RouteFab only** under "What to do" - no product row has to be picked, no
product is created, nothing is saved to Odoo; the choice is remembered. (2) No Odoo at all: leave
`ODOO_URL` and `ODOO_API_KEY` both empty and fill in `LC_PID` +
`LC_KEY`. The flat pattern then goes straight to RouteFab: no product list, the **Number** property is
optional (the file name is used when it is missing), thickness and material come from SolidWorks, and
nothing is read from or written to Odoo.

- The product is found by Internal Reference. Then (always, or only when not found - setting
  `ALWAYS_PICK_PRODUCT`) the Odoo product list opens, the same columns as the Odoo Connector: code, product, BOM,
  sheet, laser work center, DXF. Pick the row that IS this part ("This is the product" - its reference is written
  into the part's Number), or a TEMPLATE ("Use as template" - a new product is created for the part and material /
  thickness / sheet come from the template's BOM), or "New product (no template)".
- If the product (or `TEMPLATE_NUMBER` product) has a BOM with a sheet line named like
  `"[00002] Lakstas DC01 3x1250x2500"`, material, thickness and sheet size come from it. If the SolidWorks
  thickness differs, you are asked which one to use.
- Without a BOM sheet: SolidWorks thickness + part material name (or the `LC_Material` custom property).
  RouteFab then picks the raw material from its own database by material alias + thickness.
- The flat pattern DXF is exported (same as File - Save As - DXF, flat pattern) and the job opens in the
  browser. Nest, then **Save to Odoo** in RouteFab.

Attachments: right after the job is created the add-in uploads to the Odoo product (settings `ATTACH_CAD`,
`ATTACH_STEP`, `ATTACH_PDF`, all on by default): the part file (.SLDPRT), a STEP export and - when a drawing with
the same name (<part>.SLDDRW) exists next to the part - that drawing as PDF. Same-name attachments are replaced,
never duplicated. A progress window shows every step (export, Odoo lookup, RouteFab job, uploads).

Part custom properties used: `Number` (Odoo number), optional `LC_Material`, `LC_Gas` (O2 / N2 / air).
With `OPEN_APP` off the add-in calls `/api/quote` silently and writes weight, DXF and the quote summary
to Odoo itself, and copies `LC_NetKg`, `LC_UsedKg`, `LC_CutSec`, `LC_Price` into the part.

## The vault window (button "Vault")

A tab in the SolidWorks task pane with what the vault holds: products, the assemblies and parts under them, the
revision and the owner of each. It works the way SolidWorks Workgroup PDM did - no server, a shared folder
(setting `PDM_VAULT`); your copies live in your working folder (`PDM_WORKDIR`, default `Documents\RouteFab Vault`).

- **Open** - the SolidWorks file is copied into the working folder (for an assembly, the files of everything inside
  too) and SolidWorks opens the copy - read-only unless you own the item. The vault's own files are never edited.
- **Take ownership** - the item is yours to change; one owner at a time; "with everything inside" takes the parts of
  an assembly too. A document already open becomes writable.
- **Check in** - the saved files of the item (and of what is inside it and yours) become the next revisions, with your
  name, the time and your note; a document with unsaved changes is saved first. Then the ownership is given back,
  unless "keep ownership" is ticked.
- **Release ownership** - give it back without a check-in.
- **Add the open document** - a part or an assembly that is not in the vault yet goes in as new items: the files as
  saved, the structure with quantities. Library (Toolbox) parts go in by their size name, without a file.

The STEP models, flat patterns, drawings and part data in the vault come from "Send to RouteFab" (RouteFab
`pdm/checkin-solidworks.cmd` puts the last send into the vault). Every component is sent with its place in the
assembly, hidden ones too, so the vault can complete the assembly STEP that SolidWorks writes without them.

The rules are in `src/Vault.cs` (no SolidWorks types). `test.cmd` runs the same scenarios through this code, the
RouteFab command line tool and the Fusion add-in and compares what each leaves on the disk.

## Updates

From 1.4.0 the add-in tells you when a newer version is available. After a command it asks the RouteFab server
(`<LC_API>/addins/version`) at most once a day, on a background thread; the request carries no data about you,
your PC or your files. If a newer version exists you are asked once whether to open the download - nothing is
downloaded or installed without your click, and "No" is remembered for a week. Switch it off with
`CHECK_UPDATES` in Settings. The check and your answer are kept in `%APPDATA%\RouteFab\update-check.json`.

## Security

Keys live only in `%APPDATA%\RouteFab\solidworks-settings.json` on the user's PC. Odoo credentials travel
with the job to the RouteFab server, are kept in server memory while the job lives (2 h) and are never
returned to the browser. Never paste the Odoo API key into screenshots or chat.

## Troubleshooting

- Add-in not listed: run `install.cmd` as administrator again; the DLL path must not change after install
  (`/codebase` registration points at it). Antivirus may block an unsigned DLL - sign it for customers.
- "Flat pattern DXF export failed": the part needs a sheet metal body with a flat pattern.
- "RouteFab session failed": wrong `LC_PID` / `LC_KEY` or the plan has no API access (basic/pro).
- "Odoo ... 401/403": wrong `ODOO_API_KEY`, or the user lacks Manufacturing / Inventory rights.
- Material / thickness do not come from the BOM: the sheet product name must contain `T x W x H`
  (e.g. `3x1250x2500`, comma decimals allowed). The add-in reads only that name.
