# UCASE RouteFab Add-ins - Privacy Notice

Version 1.3, 3 December 2026

This notice explains what the UCASE RouteFab add-ins for SolidWorks and Autodesk Fusion, the RouteFab Connector and the optional vault store and send. Up to version 1.5 they were called the LaserCAM add-ins. The controller is MB UCASE, company code 307593691, Tremtinių g. 5, Teleičių k., Kauno r. sav., LT-53273, Lithuania, info@ucase.eu.

The website ucase.eu and the RouteFab web application (laser.ucase.eu) are covered by the privacy and cookie policy at https://www.ucase.eu/privacy.

## What stays on your computer

- Settings, in your user profile (on Windows `%APPDATA%\RouteFab\`; versions before 1.17 used `%APPDATA%\LaserCAM\`): the RouteFab contact id and key, your Odoo address and Odoo API key, the vault folder and your working folder, and defaults such as gas, sheet size and part spacing.
- On Windows the keys are stored encrypted with Windows data protection for your Windows user (SolidWorks add-in, Fusion add-in and the Connector). On macOS the Fusion add-in stores the keys in the settings file without encryption.
- A diagnostic log file in the same folder. It is not sent anywhere. Keys are never written to the log in full.
- A cache of exported files (`%APPDATA%\RouteFab\cache\`): flat patterns, drawings and STEP models made from your parts, so that an unchanged part is not exported again. It is not sent anywhere by itself.
- Where windows were last placed, and the date and answer of the last version check.

## The vault (optional)

The vault is a part of the setup of its own; if you leave it out, nothing of it is stored or shown.

- The vault is a folder you choose - on your computer or on a shared drive of your company. The add-ins and the Connector write there the files of your documents (CAD file, STEP model, flat pattern, drawing) for every revision, and a record of each document: its data from CAD, its structure, the revisions with the date, the note and the Windows user name of who checked it in, the current owner (Windows user name and computer name), notes, and which SolidWorks release each revision is saved in.
- Users, groups, projects and access rights are set by the vault's administrator in the Connector and are stored in the same folder.
- Your working folder holds copies of the documents you opened from the vault, and small files that record which revision each copy came from.
- Nothing of the vault is sent to the RouteFab server or to anybody else. Who can read the vault folder is decided by your own Windows or network permissions on that folder.
- Fusion: when you open a document from the vault or check it in, the add-in asks Fusion to save the document in Fusion's own storage, in the project that is active in Fusion. That storage belongs to your Autodesk account and is governed by Autodesk's terms; the add-in itself sends nothing there.

## What is sent to the RouteFab server (laser.ucase.eu)

- Only when you click a RouteFab command or "Nest in RouteFab" in the Connector, the job: for a part or an assembly, its structure (names, numbers, quantities, materials, thicknesses, kinds and the custom properties of the parts), the flat patterns (DXF), the drawings (PDF), the STEP models and your answers about coating and colour; your RouteFab contact id and key so that the server can check your plan. The Connector sends the same for the bills of materials you ticked in Odoo, with the files attached to those products.
- The server keeps a job, with its files, only in memory and only until it expires (up to 1 hour); it is not written to disk. A STEP file is written to a temporary file while it is being calculated and deleted right after. When the RouteFab program in your browser opens the job, it receives the job's files to show them to you.
- If you use "Save to Odoo" or "Create in Odoo" from RouteFab: your Odoo address and Odoo API key travel with the job. They are held only in the memory of the RouteFab server while the job exists (up to 1 hour), are not written to disk and are never sent to the browser.
- The server uses the data only to produce the nesting, weight, cutting time and price and, when you ask for it, to create the products in your Odoo. The server's technical logs keep the time of the request, its address and the IP address and, for STEP files, the file name and size.

## Checking for a newer version

- From version 1.4.0, when you use a command (or start the Connector), the add-in may ask the RouteFab server whether a newer version exists. It does this at most once a day.
- The request contains no data about you, your computer or your files. Like any request, it reaches the server with your IP address.
- If a newer version exists, you are asked whether to open the download page. Nothing is downloaded or installed without your click. The date of the last check and your answer are kept in `update-check.json` in the settings folder. You can switch the check off in the settings (`CHECK_UPDATES`).

## What is sent to your own Odoo

- Directly from the add-in or the Connector, or from the RouteFab server, with your API key: product and bill of materials lookups, products, bills of materials on every level, operations and times, weights, and the files you choose to attach (flat pattern, drawing, STEP model, CAD file, CAD data). The Connector reads the bills of materials and the files attached to the products you tick. This data goes to the Odoo address you entered and to nobody else.
- If you choose "Send to RouteFab only", or leave the Odoo settings empty, nothing is read from or written to Odoo.

## What the add-ins do not do

- They do not read or send files other than the part or assembly you run the command on, the files of the Odoo products you ticked, and - if you use the vault - the documents in the vault folder and your working folder.
- They do not collect usage statistics and contain no advertising or third-party trackers. The only addresses they contact are the RouteFab server and the Odoo address you entered (and, through Fusion's own saving, your Fusion storage). The download of a newer version opens in your browser from GitHub.
- They do not work in the background: nothing is sent until you click a command or start the Connector.

When a command opens RouteFab in your browser, the web application's own privacy and cookie policy applies there.

## Why we process this data

To provide the service you asked for (performance of a contract) and to keep the service secure. The data is mostly technical drawings, not personal data; the personal data involved is your account identifier, the Windows user and computer names recorded in your own vault, and, in your own Odoo, whatever your Odoo holds.

## Your rights

You can ask us what we hold about your account, and ask us to correct or delete it: info@ucase.eu. You can remove everything stored locally by uninstalling the add-ins and deleting the folder `%APPDATA%\RouteFab` (and `%APPDATA%\LaserCAM`, if a version before 1.17 left it); the vault folder and your working folder are yours to keep or delete. You may also complain to the State Data Protection Inspectorate of Lithuania (vdai.lrv.lt).
