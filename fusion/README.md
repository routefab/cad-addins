# RouteFab -> Autodesk Fusion: "Send to RouteFab" (Python add-in)

One click on the active sheet metal component: flat pattern DXF -> RouteFab (job in the browser, or
silent `/api/quote` with weight, time, price from YOUR account database) -> Odoo product by number
(Internal Reference = component Part Number) updated or created, DXF attached.

This is a one-to-one port of the SolidWorks VBA macro `solidworks/ExportToOdoo.bas`: same flow, same
messages, same Odoo and RouteFab calls. Requires build 122 on the server (`/api/quote`, `/api/job`).

Folder `fusion/RouteFab/`:

| File | What |
|---|---|
| `RouteFab.py` | the add-in (two commands: "Send to RouteFab", "RouteFab Settings") |
| `RouteFab.manifest` | Fusion add-in manifest (runs on startup) |
| `resources/16x16.png`, `32x32.png` (+ `@2x`) | button icons |

## Install (3 min)

**One file:** run the combined `installer\Output\UCASE-RouteFab-Setup-<version>.exe` (repo root, all CADs) or the Fusion-only `fusion\installer\Output\RouteFab-Fusion-Setup-<version>.exe` (no admin rights). It copies the add-in to
`%APPDATA%\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab`; Fusion loads it at the next start (or run it now
from Utilities - ADD-INS). Build it with Inno Setup 6: `ISCC.exe installer\RouteFab-Fusion.iss`.


1. Copy the folder `fusion/RouteFab` to
   `%APPDATA%\Autodesk\Autodesk Fusion 360\API\AddIns\RouteFab`
   (the folder must contain `RouteFab.py` and `RouteFab.manifest` directly; on macOS:
   `~/Library/Application Support/Autodesk/Autodesk Fusion 360/API/AddIns/RouteFab`).
2. Fusion -> **Utilities** tab -> **ADD-INS** -> **Add-Ins** tab -> select `RouteFab` -> **Run**.
   Tick **Run on Startup** so it loads every time.
3. A panel **RouteFab** with the buttons **Send to RouteFab** and **RouteFab Settings** appears on the
   **SOLID** tab (and on the **SHEET METAL** tab) of the DESIGN workspace.
4. Click **RouteFab Settings** and fill in:
   - `RouteFab contact id (LC_PID)` - your Odoo contact id (res.partner), the same one the RouteFab bridge uses;
   - `RouteFab key (LC_KEY)` - `x_studio_lasercam_key` from that contact;
   - `Odoo API key` - your Odoo user API key (Odoo -> avatar -> My Profile -> Account Security -> New API Key);
   - `Odoo URL` (your Odoo address, for example `https://mycompany.odoo.com`), default gas, sheet, spacing, price per kg.
   Click **Save**.

## A whole assembly in one click

When the active design is an assembly (it has components and you have not selected one body or one part), the same
button sends the whole product: the structure with quantities, the flat pattern of every sheet part, the drawings and
the STEP models go to RouteFab as one job. RouteFab opens with the product tree; nesting and "Create in Odoo" happen
there. No questions are asked in Fusion.

Everything that is sent is read from the model in Fusion. The vault is a place to keep files: nothing is taken from it
when you send.

1. **Structure** - the components of the design with their quantities.
2. **Data of a part** - the number from the name (`101-PLATE` -> `101`) or the Part Number, the material of the body,
   mass and size. A component with a sheet metal body is a sheet part with the thickness of its sheet metal rule. A
   part of Fusion's fastener library is a bought part. Any other part goes as "other" and is set up in RouteFab.
3. **Flat pattern** - made by Fusion from the sheet metal body. A sheet part that is a plain solid in Fusion (a body
   that came through STEP, a part modelled without the sheet metal tools) is converted to Fusion sheet metal on the
   way, so it gets its flat pattern too. Whether a plain solid is a sheet part is RouteFab's word, not the add-in's:
   the add-in sends RouteFab the STEP of the body and converts what RouteFab takes for a sheet part; the rule of
   Fusion's library is picked by the material of the body. Where RouteFab cannot tell, you are asked once, and the
   answer is kept in the design with the part. The conversion changes the design - the closing message names every
   part that was converted; save the design to keep it. What Fusion refuses to convert is named too and goes with
   its STEP. A RouteFab that gives no answer changes nothing: the plain solids go as they are, and you are told.
4. **STEP** - exported by Fusion for every item that is not bought (setting `EXPORT_STEP`).
5. **Drawing PDF** - made by Fusion from its own drawings of the design and of the designs linked into it. Fusion
   opens each drawing, exports it and closes it again; one you have open stays open. Which drawing belongs to which
   part goes by the name: a drawing named after a part ("101-PLATE Drawing") is the drawing of that part; the one
   other drawing of a design belongs to the part with the name of that design; a part sent alone takes the only
   drawing there is. Drawings that fit no part are listed in the closing message. The design must be saved in
   Fusion - an unsaved one has no drawings.
6. **Threads and countersinks** - for every made part: threads from the thread features of the component and from
   the tapped holes of the Hole command, countersinks from the shape - a conical face of a hole that opens from a
   smaller round edge to a larger one. A body that came through STEP has no thread features, so it shows none. The
   log `%APPDATA%\RouteFab\fusion-addin.log` says what was read for each part.

The sending starts right after you press the button, when Fusion has finished the command: only then can it open and
close the drawings.

## One part

Select one sheet metal body or one part first to send that part alone. It goes the same road as an assembly: the part
is the product and its only part, with the same data, drawing and STEP. With Odoo filled in, the Send dialog comes
first; its two "Send to RouteFab" choices lead to this road (the Odoo product is found and created from RouteFab, the
product row picked in the dialog is not used), "Send files straight to the Odoo product" works as before. With "Open
RouteFab in the browser" switched off the part is quoted silently, as before.

## The vault window (button "Vault")

A panel beside the model with what the vault holds: products, the assemblies and parts under them, the revision and
the owner of each. It works the way SolidWorks Workgroup PDM does - no server, a shared folder:

- **Open** - the model is copied into your working folder (setting `PDM_WORKDIR`, "Working folder") and Fusion opens
  the copy as a new document. The vault's own files are read-only and never edited.
- **Take ownership** - the item is yours to change; one owner at a time. Others see your name on it.
- **Check in** - the design open in Fusion is exported (STEP and Fusion archive) and becomes the next revision, with
  your name, the time and your note. The structure is written as it is in the Fusion model; parts the vault did not
  know are added. Only the owner can check in. A design that is not in the vault yet is checked in as a new item.
- **Release ownership** - give it back without a check-in.
- The files of an item (STEP, flat pattern, drawing, SolidWorks file) open as copies in the program Windows uses
  for them.

Fusion itself always lets you edit an open document; "read-only" here means that without ownership your changes
cannot go into the vault.

The add-in is three files in one folder: `RouteFab.py`, `lcvault.py` (the vault rules) and `vault.html` (the panel).

## Settings

Stored in `%APPDATA%\RouteFab\fusion-settings.json` (created with defaults on the first run; you can
also edit the file by hand). The keys match the VBA macro constants:

| Key | Default | Meaning |
|---|---|---|
| `LC_API` | `https://laser.ucase.eu/api` | RouteFab server API |
| `LC_PID` | `0` | Odoo contact id that holds the RouteFab plan |
| `LC_KEY` | `""` | RouteFab key from that contact |
| `ODOO_URL` | *(empty)* | Odoo base URL, for example `https://mycompany.odoo.com` |
| `ODOO_API_KEY` | `""` | Odoo user API key |
| `ODOO_DB` | `""` | empty = default database (Odoo Online) |
| `NUMBER_PROPERTY` | `Number` | unused in Fusion - the Odoo number is the component **Part Number** |
| `TEMPLATE_NUMBER` | `""` | product whose BOM sheet line is used when the part's product has no BOM yet |
| `USE_ODOO_SHEET` | `true` | material / thickness / sheet size from the Odoo BOM sheet line |
| `DEFAULT_GAS` | `O2` | O2 / N2 / air |
| `SHEET_W`, `SHEET_H`, `SHEET_MARGIN` | `1250`, `2500`, `5` | sheet (mm) when Odoo has no sheet line |
| `SPACING` | `5` | part spacing mm |
| `PRICE_PER_KG` | `0.9` | material price EUR/kg |
| `QUANTITY` | `1` | quantity for the quote (sheet count); weight/time are per piece |
| `OPEN_APP` | `true` | true: open RouteFab in the browser; false: silent `/api/quote` + write to Odoo from the add-in |
| `SEND_ODOO_FROM_APP` | `true` | true: RouteFab's "Save to Odoo" writes to Odoo directly (credentials travel with the job, server memory only) |
| `PDM_VAULT` | `""` | folder of the shared vault (the "Vault" button: open, take ownership, check in); empty = no vault |
| `PDM_WORKDIR` | `""` | your working folder: copies of the files opened from the vault; empty = `Documents\RouteFab Vault` |
| `EXPORT_STEP` | `true` | sending an assembly: the STEP models travel to RouteFab too |

In the settings dialog the two keys are shown masked (`****1234`); leave a key field empty to keep the
stored value. The add-in never logs or displays a key in full.

## Modes

- `OPEN_APP = true` (default): the add-in creates a RouteFab job and opens it in the browser, then
  returns immediately. In RouteFab you nest and click **Save to Odoo**: weight, DXF, BOM sheet quantity
  (kg with waste) and the laser operation time go straight into your Odoo. Your Odoo URL + API key travel
  with the job and are kept only in the RouteFab server memory while the job lives (2 h); they never reach
  the browser (`SEND_ODOO_FROM_APP = true`).
- `OPEN_APP = false`: silent `/api/quote`, no browser, result in 5-15 s, written to Odoo by the add-in
  (weight, DXF attachment, quote summary) and shown in a message box.

## Without Odoo (RouteFab only)

Two ways:

1. Odoo is set up, but this part should go to RouteFab only: in the Send dialog choose **Send to RouteFab
   only** under "What to do". No product row has to be picked, no product is created and nothing is saved
   to Odoo. The choice is remembered for the next send.
2. No Odoo at all: as below.

Leave `ODOO_URL` and `ODOO_API_KEY` both empty and fill in `LC_PID` + `LC_KEY`. **Send to RouteFab** then
sends the flat pattern straight to RouteFab: no product list, no Part Number question (the Part Number
is used as the part name when it is set, otherwise the component name), thickness and material come
from Fusion, and nothing is read from or written to Odoo. With `OPEN_APP = true` RouteFab opens in the
browser for nesting and file download; with `OPEN_APP = false` the quote (weight, time, price) is shown
in a message box and stored in the component attributes. Filling in only one of the two Odoo fields is
treated as an unfinished Odoo setup and the add-in asks for the missing one.

## Where material, thickness and sheet come from (setting `USE_ODOO_SHEET`)

`true` (default): from the Odoo product's BOM sheet line (e.g. `DC01 3x1250x2500`): thickness = smallest
of the three numbers, sheet = the other two, material = the whole text; RouteFab finds the material by its
name or "Other names" (add `DC01` to Carbon steel once). If the product has no BOM, the BOM of the product
`TEMPLATE_NUMBER` is used. Fusion material names are ignored; if the Fusion sheet metal thickness differs
from the Odoo sheet by more than 0.05 mm, the add-in asks which one to use.
`false`: thickness from the sheet metal rule, material from the body material (Fusion physical material name).

No BOM and no template: RouteFab picks the raw material itself from its own list by the Fusion material
name (aliases such as DC01, S235, AISI 304 in Database -> Materials -> Other names) and the sheet
thickness; if nothing matches, pick it from the **Odoo sheet** list in RouteFab. "Save to Odoo" is locked
until a sheet is picked, then it creates the BOM (sheet line in kg per piece), the work center
"Laser <code>" and the laser operation exactly like the RouteFab Odoo module (see `solidworks/README.md`).

## Use

1. Open a sheet metal design (the body must be sheet metal: Sheet Metal -> Convert to Sheet Metal, or
   built with Flange). The add-in creates the flat pattern itself if there is none (stationary face =
   largest planar face); an existing flat pattern is reused.
2. Component **Part Number** = Odoo number (Internal Reference). Set it in the component Properties
   (right-click the component -> Properties -> Part Number). If it is not set (Fusion defaults it to the
   component name), the add-in asks for the number and writes it back into the Part Number.
3. Nothing selected = root component. Select exactly one component (occurrence) in the browser to send
   that component instead.
4. Click **Send to RouteFab** (SOLID tab -> RouteFab panel).
   `OPEN_APP = true`: the browser opens RouteFab with the part; nest, then click "Save to Odoo".
   `OPEN_APP = false`: after 5-15 s the message with net/gross kg, time, price, parts per sheet appears.

Gas: `DEFAULT_GAS` from the settings (the macro's per-part `LC_Gas` / `LC_Material` custom properties
have no Fusion equivalent in this version).

Material matching: the Fusion material name (e.g. `Steel`, `DC01`) must match a RouteFab database
material by name **or by one of its "Other names"** (RouteFab -> Equipment settings -> Database ->
column "Other names"). Case does not matter.

## What is written to Odoo

| Where | What |
|---|---|
| `product.product` | found by `default_code` = Part Number (fallback: name starts with the number); created when missing (`name`, `default_code`, `type: consu`) after a confirmation |
| `product.product.weight` | net kg (area without holes x thickness x density) - `OPEN_APP = false` only; otherwise RouteFab writes it |
| attachment (`ir.attachment` on `product.template`) | flat pattern DXF (`<number>.dxf`, `application/dxf`) |
| `x_studio_lasercam_quote` (optional Studio Text field on the product) | JSON: net/gross kg, time, price, parts per sheet, thickness, material, gas, date (skipped silently if the field does not exist) |

Read from Odoo: `mrp.bom` of the product template -> `mrp.bom.line` -> first line whose product name
parses as `T x W x H` (thickness 0 < T <= 100). Its product id is sent to RouteFab as `sheetProductId`.

In silent mode the result is also written into the component as attributes (group `RouteFab`:
`LC_NetKg`, `LC_UsedKg`, `LC_CutSec`, `LC_Price`).

All Odoo calls use the JSON-2 API (`POST {ODOO_URL}/json/2/<model>/<method>`, bearer API key, Odoo 17+ /
Odoo Online). Numeric ids are sent unquoted in domains (a quoted id on a many2one field makes Odoo
search by name).

## Updates

From 1.4.0 the add-in tells you when a newer version is available. After a command it asks the RouteFab server
(`<LC_API>/addins/version`) at most once a day, on a background thread; the request carries no data about you,
your PC or your files. If a newer version exists you are asked once whether to open the download - nothing is
downloaded or installed without your click, and "No" is remembered for a week. Switch it off with
`CHECK_UPDATES` in Settings. The check and your answer are kept in `%APPDATA%\RouteFab\update-check.json`.

## Troubleshooting

- "No sheet metal body in component" - the body is not sheet metal. Sheet Metal tab -> Convert to Sheet
  Metal (pick a face, choose a sheet metal rule), then run again.
- "Flat pattern failed" - the body has no planar top/bottom face, or the component already has a flat
  pattern that is broken (delete it from the timeline and run again).
- "Sheet metal thickness not found" - no active sheet metal rule on the component; type the thickness
  in mm when asked, or set `USE_ODOO_SHEET = true` with a BOM sheet line.
- Part Number: set it in the component Properties. Fusion defaults it to the component name, so the add-in
  asks and writes the Odoo number when the Part Number equals the name.
- "RouteFab session failed" - wrong `LC_PID`/`LC_KEY`, or the plan is not Basic/Pro.
- `/api/quote` 409 - the account has no technology database yet: open RouteFab once while logged in.
- `/api/quote` 404 - the server does not have build 122 yet.
- "Odoo ... -> 401/403" - API key or access rights (the user must be able to see products).
- The add-in does not appear - the folder name and the file names must all be `RouteFab`
  (`AddIns\RouteFab\RouteFab.py`, `RouteFab.manifest`); check Utilities -> ADD-INS -> Add-Ins tab.
- Fusion **Personal Use** licence is non-commercial: using the add-in for paid work requires a commercial
  Fusion licence.
- Anything else: copy the message (it contains the Python traceback) to me together with the Fusion version.

## Attachments and progress (1.0.3)

Right after the RouteFab job is created the add-in uploads the Fusion archive (.f3d) and a STEP export of the sent
component to the Odoo product (settings `ATTACH_CAD`, `ATTACH_STEP`, on by default). Same-name attachments are
replaced. A Fusion progress dialog shows every step (flat pattern, Odoo lookup, DXF, RouteFab job, uploads).
