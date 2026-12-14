# UCASE RouteFab: SolidWorks and Fusion 360 to nesting and Odoo

Open-source add-ins that take a product from the CAD model to production in **Odoo**. One button in SolidWorks or
Fusion 360 sends a single part or a whole assembly - its structure, the flat patterns of the sheet metal parts with
their bends, threads and countersinks, the PDF drawings and the STEP models - to **RouteFab**
(https://laser.ucase.eu), a browser tool for sheet metal production: it unfolds the 3D model, nests the parts on
sheets and works out the weight, the cutting and bending time and the price. From there the product is created in
Odoo: products, bills of materials on every level, operations and times, with the files attached.

The **Connector** does the same in the other direction for Odoo Enterprise / Online, where custom modules cannot be
installed: it reads whole bills of materials from Odoo and opens them in RouteFab. The optional **vault** keeps the
CAD documents with revisions, owners and projects in a shared folder - no server needed. The vault is a bonus:
it is free to use.

## Download

Windows installer (SolidWorks add-in, Fusion 360 add-in, Connector, vault in one setup):
**https://github.com/routefab/cad-addins/releases/latest** - download `UCASE-RouteFab-Setup-<version>.exe`
(up to 1.5.1: `LaserCAM-Setup-<version>.exe`), run it, tick the parts you need. Requirements: Windows 10/11 64-bit,
.NET Framework 4.5.2 or newer (built in), SolidWorks 2016+ and/or Fusion 360.

| Folder | What | Language |
|---|---|---|
| `solidworks/addin/` | SolidWorks add-in (2016 and newer): RouteFab tab, Send dialog, whole assembly send, vault pane | C# (.NET Framework 4.5.2+) |
| `solidworks/ExportToOdoo.bas` | The first single-part flow as a plain VBA macro (zero-install option) | VBA |
| `fusion/RouteFab/` | Fusion 360 add-in: Send to RouteFab, vault panel | Python |
| `odoo-connector/` | Connector desktop app: whole bills of materials from Odoo to RouteFab; the vault's documents without the CAD program (tree, flat pattern, 3D view, added files); vault administration | C# (WinForms) |
| `installer/` | One Windows setup for all of the above (Inno Setup 6) | Inno Setup |
| `tools/` | Small helpers used by the build | |
| `branding/` | Icons and installer images | |

The add-ins started under the name LaserCAM. Since 1.17 every folder, file and setting is named RouteFab; an upgrade
moves the settings and folders of an earlier version to the new names (see `installer/README.md`).

The RouteFab server, nesting engine and web app are **not** part of this repository: the add-ins talk to the
public API with the user's account key, and the user's Odoo API key is used only to read / write the user's own
Odoo. Every call the add-ins make is visible in this code - that is the point of publishing it.

## Plans

- **Free** - send files straight to the Odoo product (DXF, STEP, PDF, CAD). Needs only your Odoo API key.
- **Basic** - send to RouteFab: nesting, weight, cutting time, "Save to Odoo" (sheet quantity, work center,
  operation time). Needs a RouteFab account key.
- **Pro** - Connector: bills of materials in and out of RouteFab, new products from DXF.

## The vault (optional)

A part of the setup of its own; left out, nothing of it is shown anywhere. The vault is a plain folder on a shared
drive: every part and assembly once, with its files (CAD, STEP, flat pattern, drawing) kept per revision. Documents
are opened as copies in your working folder, changed after taking ownership (one owner at a time) and checked in as
the next revision; nothing is ever overwritten. Projects and access (none / read / write / manage) are set in the
Connector. The SolidWorks add-in records which SolidWorks release each revision is saved in, so an older SolidWorks
can still open the documents it can read.

## Build

- SolidWorks add-in: copy `SolidWorks.Interop.sldworks.dll`, `SolidWorks.Interop.swconst.dll`,
  `SolidWorks.Interop.swpublished.dll` from your SolidWorks installation (`api\redist\`, use the oldest version
  you support) into `solidworks/addin/lib/`, then run `solidworks/addin/build.cmd`. The C# compiler that ships
  with Windows is enough - no Visual Studio needed.
- Connector: `odoo-connector/build.cmd` (shares `Http.cs`, `Settings.cs`, `AppFolders.cs`, `SettingsForm.cs` and the vault files with
  the add-in).
- Fusion 360 add-in: no build; copy `fusion/RouteFab/` to `%APPDATA%\Autodesk\Autodesk Fusion 360\API\AddIns\`.
- Installer: Inno Setup 6, `ISCC.exe installer\RouteFab-Setup.iss`.

Each folder has its own README with install and usage details.

## Keys and privacy

Keys are entered once in the add-in Settings dialog and stored in `%APPDATA%\RouteFab\*.json`, encrypted with
Windows DPAPI for the current user. The Odoo API key travels with a RouteFab job only when you send to RouteFab, is
kept in server memory for at most one hour (deleted one minute after a successful "Save to Odoo") and is never
written to disk or returned to the browser.

What the add-ins store and send, in full: [PRIVACY.md](PRIVACY.md).

## License

LGPL-3.0 (see `LICENSE` and `GPL-3.0.txt`). Copyright UCASE MB, Lithuania. Contact: info@ucase.eu.
