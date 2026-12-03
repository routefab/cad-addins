# RouteFab Odoo Connector (Odoo Enterprise / Online, no module)

The same job as the LaserCAM Odoo module's **Nest in LaserCAM** button, for Odoo editions where custom modules
cannot be installed (Odoo Online / Enterprise SaaS). Nothing is installed in Odoo: the desktop app reads the
bills of materials through the standard Odoo API with the user's own API key, and the RouteFab server plays the
module's role for the round trip.

```
Connector (PC)  --BOM CSV + WC CSV + DXF + Odoo key-->  RouteFab server  --?job=&src=-->  RouteFab app (browser)
RouteFab app  --"Save to Odoo" (fixes CSV / new products JSON)-->  RouteFab server  --Odoo API-->  your Odoo
```

## Use

1. Start **RouteFab Odoo Connector** (Start menu). First start asks for the keys once: `LC_PID` / `LC_KEY`
   (your RouteFab contact id + key) and `ODOO_URL` / `ODOO_API_KEY` (Odoo: My Profile - Account Security -
   New API Key). Stored in `%APPDATA%\LaserCAM\solidworks-settings.json`, shared with the SolidWorks add-in.
2. Type a product code or name, Search. The list shows the newest 100 bills of materials: code, product,
   components, the sheet line (raw material named like `3x1250x2500`), the laser work center and whether a DXF
   is attached (grey = no DXF).
3. Tick one or more, click **Nest in RouteFab**. The browser opens RouteFab with the BOM wizard - exactly as
   from the module: products, quantities, the raw material from the BOM sheet line, work centers.
   *Template only* (default on) = the exported product is only the template for new products and is not nested
   itself; untick to nest and update it (the module's "tpl" flag).
4. Nest, then **Save to Odoo** in the BOM wizard. The RouteFab server writes the same things the module writes:
   sheet line kg per unit, work center "Laser <code>" (copied from the BOM's laser work center, parameters kept),
   parts per sheet (Product Capacities), operation time, new products (copy of the template + BOM + raw material
   line + DXF attachment + min/max reordering rule).

## Whole product (from 1.0.8)

Every ticked bill of materials is read down to its last level, the same way the Odoo module sends a whole product
(`FabTree.cs`, a port of the module's `fab_tree`):

- the product structure - RouteFab shows it as a tree, so every ticked product and everything under it is seen at
  once, whatever sheet thickness each part has;
- the sheet parts found in the structure go to nesting (a product goes to nesting when its CAD data file names the
  stage "cut"; without that file - when a DXF is attached);
- the CAD data file of every product that has one (`<code>.cad.json`, attached when the product was created from
  CAD): which holes are threads or countersinks, bends, coating;
- the 3D model (STEP) of the made products that are not nested - assemblies, bending stages;
- the drawings (PDF), as before.

One job holds at most about 27 MB of files; 3D models that do not fit are left out and named in the status line.

Raw material: from the BOM sheet line, like the module. If the BOM has no sheet line, RouteFab guesses from its
own raw-material table (material alias + thickness) and otherwise asks you to pick one.

## Keys and security

The Odoo API key travels with the job to the RouteFab server and stays only in server memory: deleted one
minute after the last successful "Save to Odoo" and in any case after 1 hour. It is never written to disk or
logs and never sent to the browser. The job link works once (claim) and expires after 1 hour.

The key inherits the rights of the Odoo user who created it. Needed: **Manufacturing: Administrator** (work
centers, operations, BOMs) and **Inventory: User** (products, attachments, reordering rules). No system
administrator rights are required.

## Updates

From 1.4.0 the Connector tells you when a newer version is available. At start it asks the RouteFab server
(`<LC_API>/addins/version`) at most once a day, on a background thread; the request carries no data about you,
your PC or your files. If a newer version exists you are asked once whether to open the download - nothing is
downloaded or installed without your click, and "No" is remembered for a week. Switch it off with
`CHECK_UPDATES` in Settings. The check and your answer are kept in `%APPDATA%\LaserCAM\update-check.json`.

## Odoo versions

Odoo 14 and newer (operations on the BOM; Odoo 18+ Product Capacities). Odoo Online is always the latest.

## Build

`build.cmd` (C# compiler that ships with Windows; shares `Http.cs`, `Settings.cs`, `SettingsForm.cs`,
`Branding.cs` with `..\solidworks\addin\src`). Output `bin\LaserCAM.OdooConnector.exe`. Installed by the combined
`installer\LaserCAM-Setup.iss` (component "Odoo Connector").

Server side: `packages/server/src/odoo-bridge.ts` (port of the module's import wizard) and the routes
`POST /api/odoo-job`, `GET /api/lasercam/nest/job/<token>`, `POST /api/lasercam/nest/result/<token>`,
`POST /api/lasercam/nest/products/<token>`. Test: `node scripts/odoo-bridge-check.mjs` (mock Odoo, 29 checks).

Whole product: `packages/server/src/odooJobWhole.ts` checks the tree, the 3D models and the CAD data files and hands
them to the app unchanged. Tests against a local test Odoo with the module `ucase_fab` installed:
`node scripts/connector-parity-check.mjs` (the module is the judge: the same BOM through the module and through the
Connector's code must give the same data, field by field) and `node scripts/connector-multi-check.mjs` (several
ticked products, opened in the app). Both compile `test\FabTreeDump.cs` together with the Connector's sources.
