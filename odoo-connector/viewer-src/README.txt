The 3D view of a STEP file in the Connector ("Vault documents", a STEP file chosen).

  viewer.mjs   the page script: reads the STEP file that the page carries, draws it with three.js
  viewer.css   the page's styles

The Connector expects the built viewer in the folder "viewer" beside RouteFab.Connector.exe (the setup takes it from
odoo-connector\viewer):

  viewer.js      viewer.mjs bundled with three.js (https://threejs.org, MIT) into one classic script
                 (esbuild: bundle, format iife, target es2020)
  viewer.css     a copy of viewer.css
  occt.js        dist/occt-import-js.js of the npm package occt-import-js 0.0.23
                 (https://github.com/kovacsv/occt-import-js, LGPL-2.1; it carries Open CASCADE Technology)
  occt-wasm.js   one line:  window.ROUTEFAB_OCCT_WASM="<dist/occt-import-js.wasm as base64>";
                 - a page opened from a file may load scripts but may not fetch a .wasm file
  licenses\      the licence texts of three.js, occt-import-js and Open CASCADE Technology

Nothing is asked from a network when the view runs: every file is local, and the model stays on the computer.
The built viewer is not a part of this repository: it holds other projects' code in built form.
