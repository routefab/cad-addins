# -*- coding: utf-8 -*-
"""Tests of the Fusion add-in: sending an assembly, without Fusion.

The Fusion model is made of plain stand-in objects (a component, its occurrences, bodies, the files of Fusion's own
storage); the network and the windows are stand-ins (as in test_routefab_addin.py). The vault is a real folder in a
temporary place, in the format the vault itself writes: the sending must read nothing from it.
Run (from the project folder):  python fusion/test_assembly_send.py
"""
import base64
import json
import os
import sys
import tempfile
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from test_routefab_addin import LC, ODOO, Cmd, World, load_addin   # noqa: E402
from test_routefab_addin import Comp as PartComp               # noqa: E402  (one sheet metal part)
from test_routefab_addin import Solid as PlainPart             # noqa: E402  (one plain solid part)

FUSION_DXF = "0\nSECTION\n0\nENDSEC\n0\nEOF\n"                 # what the stand-in of Fusion's flat pattern export writes


class Coll(list):
    """A Fusion collection: .count and .item(i)."""
    @property
    def count(self):
        return len(self)

    def item(self, i):
        return self[i]


class Body(object):
    def __init__(self, sheet=False, material=""):
        self.isSheetMetal = sheet
        self.material = types.SimpleNamespace(name=material) if material else None


class Occ(object):
    def __init__(self, comp):
        self.component = comp


class Comp(object):
    def __init__(self, name, children=(), sheet=False, material="", mass=0.0, part_number=None, cid=None, bodies=1):
        self.name = name
        self.id = cid or ("id:" + name)
        self.partNumber = name if part_number is None else part_number
        self.occurrences = Coll(Occ(c) for c in children)
        self.bRepBodies = Coll(Body(sheet, material) for _ in range(0 if children else bodies))
        self.physicalProperties = types.SimpleNamespace(mass=mass, area=250.0)   # kg, cm2


def model():
    """100-FRAME-SUR: 2 x 110-SUB-DAZ (each holds 3 x 101-PLATE and 1 nut), 8 nuts, a sheet metal part made in Fusion, a block."""
    plate = Comp("101-PLATE", material="Steel", mass=0.4)
    nut = Comp("hex nut_din_900-DIN934 M4")
    sub = Comp("110-SUB-DAZ", children=[plate, plate, plate, nut])
    native = Comp("120-NATIVE", sheet=True, material="Aluminum 5052", mass=0.2)
    block = Comp("130-BLOCK", material="Steel", mass=1.5)
    root = Comp("100-FRAME-SUR v2", children=[sub, sub] + [nut] * 8 + [native, block])
    return types.SimpleNamespace(rootComponent=root), dict(plate=plate, nut=nut, sub=sub, native=native, block=block, root=root)


PLANE = 0                                                      # the stand-in of adsk.core.SurfaceTypes.PlaneSurfaceType
RULES = ("Steel (in)", "Steel (mm)", "Aluminum (mm)", "Stainless Steel (mm)")


class SheetBody(object):
    """A plain solid as Fusion shows it - a rectangular piece of that size: its flat faces and the one call of Fusion
    the add-in needs, the conversion to sheet metal.
    converts: True - Fusion converts it; False - Fusion takes the command and nothing changes; "raises" - Fusion refuses."""
    def __init__(self, size_mm=(100.0, 50.0, 2.0), material="Steel", converts=True, solid=True):
        a, b, t = (v / 10.0 for v in size_mm)
        self.isSheetMetal, self.isSolid = False, solid
        self.material = types.SimpleNamespace(name=material) if material else None
        flat = lambda area: types.SimpleNamespace(geometry=types.SimpleNamespace(surfaceType=PLANE), area=area)       # noqa: E731
        self.faces = Coll([flat(a * t), flat(a * b), flat(a * b), flat(b * t)])
        self.converts = converts
        self.converted_with = None
        self.converted_face = None

    def convertToSheetMetal(self, face, rule):
        if self.converts == "raises":
            raise RuntimeError("The body is not of uniform thickness")
        self.converted_with = rule.name
        self.converted_face = face
        self.isSheetMetal = bool(self.converts)
        return bool(self.converts)


def with_sheet_tools(m, design):
    """Fusion's library of sheet metal rules and its name for a flat face."""
    m.adsk.core.SurfaceTypes = types.SimpleNamespace(PlaneSurfaceType=PLANE)
    design.librarySheetMetalRules = Coll(types.SimpleNamespace(name=n) for n in RULES)
    return design


class DataFile(object):
    """A file of Fusion's own storage: a design, or a drawing (f2d) made from one."""
    def __init__(self, name, ext="f3d", drawings=()):
        self.name, self.id, self.fileExtension = name, "urn:" + name, ext
        self.parentReferences = Coll(DataFile(d, "f2d") for d in drawings)


def saved(design, name, drawings=(), linked=()):
    """The design is saved in Fusion's storage under that name and has those drawings.
    linked = [(name of a design linked into it, the drawings of that one)]."""
    refs = Coll(types.SimpleNamespace(dataFile=DataFile(n, drawings=d)) for n, d in linked)
    document = types.SimpleNamespace(isSaved=True, dataFile=DataFile(name, drawings=drawings), allDocumentReferences=refs,
                                     isActive=True, activated=0)

    def activate():
        document.activated += 1
        document.isActive = True
        return True
    document.activate = activate
    design.parentDocument = document
    return design


def make_vault(folder):
    """The vault on disk: 100 (2 x 110, 8 x 900), 110 (3 x 101, 2 x 900), 101 with all its files, 900 is bought.
    What it says about 101-PLATE differs from the model in Fusion on purpose (DC01, 2 mm, threads, files of another CAD)."""
    os.makedirs(os.path.join(folder, "items"))
    index = {"format": "cad-vault", "version": 1, "name": "T", "updatedAt": "", "items": {}}

    def put(name, item, children=(), files=()):
        d = os.path.join(folder, "items", name)
        os.makedirs(os.path.join(d, "r001"))
        frec = {}
        for kind, data in files:
            fname = "%s.%s" % (name, kind)
            with open(os.path.join(d, "r001", fname), "wb") as f:
                f.write(data)
            frec[kind] = {"name": fname, "rev": 1, "sha1": "x", "bytes": len(data)}
        rec = {"format": "cad-vault-item", "version": 1, "key": name.lower(), "name": name, "rev": 1, "item": dict(item, name=name),
               "children": [{"key": c.lower(), "name": c, "qty": q} for c, q in children], "files": frec, "history": []}
        if item.get("number"):
            rec["number"] = item["number"]
        with open(os.path.join(d, "item.json"), "w", encoding="utf-8") as f:
            json.dump(rec, f)
        index["items"][name.lower()] = {"name": name, "kind": item["kind"], "rev": 1, "dir": name, "files": [k for k, _ in files], "children": len(children)}

    put("100-FRAME-SUR", {"kind": "assembly", "number": "100"}, [("110-SUB-DAZ", 2), ("900-DIN934 M4", 8)], [("step", b"STEP-100"), ("pdf", b"%PDF-100")])
    put("110-SUB-DAZ", {"kind": "assembly", "number": "110"}, [("101-PLATE", 3), ("900-DIN934 M4", 2)], [("step", b"STEP-110")])
    put("101-PLATE", {"kind": "sheet", "number": "101", "material": "DC01", "sheet": {"thicknessMm": 2, "bends": 1}, "threads": [{"size": "M4", "count": 2}]},
        files=[("step", b"STEP-101"), ("dxf", b"0\nSECTION\n0\nEOF\n"), ("pdf", b"%PDF-101")])
    put("900-DIN934 M4", {"kind": "purchased", "number": "900"})
    with open(os.path.join(folder, "vault.json"), "w", encoding="utf-8") as f:
        json.dump(index, f)
    return folder


def ro_vault(folder):
    """The vault the way the vault window hands it to the helpers it shares with the sending (as _ro does)."""
    with open(os.path.join(folder, "vault.json"), "r", encoding="utf-8") as f:
        return {"dir": folder, "items": json.load(f)["items"]}


class AsmWorld(World):
    """The add-in with an assembly model: it also answers the STEP upload and "exports" STEP from Fusion."""
    def __init__(self, settings, design=None, step_status=200):
        World.__init__(self, settings)
        m, w = self.m, self
        self.design = design if design is not None else model()[0]
        self.exported = []          # names of the components whose STEP was exported by Fusion
        self.flat_made = []         # components for which Fusion made the flat pattern
        m.assembly_design = lambda: w.design
        self.log_path = os.path.join(tempfile.mkdtemp(prefix="lc-log-"), "fusion-addin.log")
        m.LOG_PATH = self.log_path
        m.body_material_name = lambda body: body.material.name if body is not None and body.material else ""
        base_http = m.http

        def http(method, url, body=None, headers=None, timeout=600):
            if "/job/" in url and url.endswith("/step"):
                w.http_calls.append((method, url, body))
                return step_status, "{}"
            return base_http(method, url, body, headers, timeout)
        m.http = http

        def export_step(design, comp, path):
            w.exported.append(comp.name)
            with open(path, "w", encoding="utf-8") as f:
                f.write("ISO-10303-21; " + comp.name)
            return True
        m.export_step = export_step

        def ensure_flat_pattern(comp, body):
            w.flat_made.append(comp.name)
            return object()
        m.ensure_flat_pattern = ensure_flat_pattern
        m.sheet_thickness_mm = lambda comp, fp: 1.5


class VaultNames(unittest.TestCase):
    """What the vault window still shares with the sending: one key for one part, and finding a part by its name."""
    def setUp(self):
        self.m = load_addin()
        self.dir = make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v"))

    def test_key_is_the_same_rule_as_in_the_vault_tool(self):
        k = self.m.vault_key
        self.assertEqual(k("101-PLATE"), "101-plate")
        self.assertEqual(k("101-PLATE.SLDPRT"), "101-plate")
        self.assertEqual(k("101-PLATE v3"), "101-plate")
        self.assertEqual(k("101-PLATE:2"), "101-plate")
        self.assertEqual(k("101-PLATE (1)"), "101-plate")
        self.assertEqual(k("  101-PLATE   v12 "), "101-plate")
        self.assertEqual(k("900-DIN934  M4.step"), "900-din934 m4")
        self.assertEqual(k("09000-DIN2093-4.2x8x0.2"), "09000-din2093-4.2x8x0.2")

    def test_item_is_found_under_fusion_spellings(self):
        v = ro_vault(self.dir)
        self.assertEqual(self.m.vault_item(v, "101-PLATE v4")["name"], "101-PLATE")
        self.assertEqual(self.m.vault_item(v, "101-plate:1")["item"]["sheet"]["thicknessMm"], 2)
        self.assertIsNone(self.m.vault_item(v, "555-UNKNOWN"))
        self.assertIsNone(self.m.vault_item(None, "101-PLATE"))

    def test_library_part_from_step_is_found_by_the_end_of_its_name(self):
        # SolidWorks writes a Toolbox part into STEP as "<library file>_<size>": the vault knows it by the size
        v = ro_vault(self.dir)
        self.assertEqual(self.m.vault_item(v, "hex nut_din_900-DIN934 M4")["name"], "900-DIN934 M4")
        self.assertIsNone(self.m.vault_item(v, "hex nut_din_900-DIN934 M5"))

    def test_the_sending_has_no_reader_of_the_files_of_the_vault(self):
        for gone in ("vault_file", "vault_open", "asm_vault_diff"):
            self.assertFalse(hasattr(self.m, gone), gone)


class Tree(unittest.TestCase):
    def setUp(self):
        self.m = load_addin()

    def test_assembly_or_single_part(self):
        design, c = model()
        self.assertTrue(self.m.is_assembly(design))
        self.assertFalse(self.m.is_assembly(types.SimpleNamespace(rootComponent=Comp("PART", sheet=True))))
        # one component inside the document that holds the part: still a single part, as before
        self.assertFalse(self.m.is_assembly(types.SimpleNamespace(rootComponent=Comp("DOC", children=[Comp("PART", sheet=True)]))))
        self.assertFalse(self.m.is_assembly(object()))

    def test_tree_counts_each_child_per_one_parent(self):
        design, c = model()
        nodes, root = self.m.asm_tree(design.rootComponent)
        self.assertEqual(len(nodes), 6)
        kids = {nodes[uid]["name"]: qty for uid, qty in nodes[root]["children"]}
        self.assertEqual(kids, {"110-SUB-DAZ": 2, "hex nut_din_900-DIN934 M4": 8, "120-NATIVE": 1, "130-BLOCK": 1})
        sub = nodes[self.m._comp_uid(c["sub"])]
        self.assertEqual({nodes[uid]["name"]: qty for uid, qty in sub["children"]}, {"101-PLATE": 3, "hex nut_din_900-DIN934 M4": 1})
        self.assertEqual(nodes[root]["name"], "100-FRAME-SUR")

    def test_document_that_only_wraps_the_assembly_of_its_own_name_is_skipped(self):
        # File > Open of a STEP may give: document "100-FRAME-SUR v1" -> one component "100-FRAME-SUR" -> the real tree
        design, c = model()
        inner = c["root"]
        inner.name = "100-FRAME-SUR"
        doc_root = Comp("100-FRAME-SUR v1", children=[inner], cid="doc")
        self.assertIs(self.m.asm_root(doc_root), inner)
        self.assertTrue(self.m.is_assembly(types.SimpleNamespace(rootComponent=doc_root)))
        # a document with another name is a level of its own and stays
        other = Comp("MACHINE", children=[inner], cid="doc2")
        self.assertIs(self.m.asm_root(other), other)
        # and a plain assembly is its own root
        self.assertIs(self.m.asm_root(inner), inner)

    def test_document_without_a_name_of_its_own_around_the_product_is_skipped_too(self):
        # an unsaved import: the document is "Untitled" (or carries a date stamp), the one component inside is the product
        design, c = model()
        c["root"].name = "100-FRAME-SUR"
        for unnamed in ("Untitled", "(Unsaved)", "2026-11-12 10.33.01"):
            self.assertIs(self.m.asm_root(Comp(unnamed, children=[c["root"]], cid="doc")), c["root"], unnamed)
        # the vault window also asks the vault: an inner one it knows inside a document it does not
        vault = ro_vault(make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v")))
        self.assertIs(self.m.asm_root(Comp("COPY OF THE FRAME", children=[c["root"]], cid="doc4"), vault), c["root"])
        self.assertIsNot(self.m.asm_root(Comp("COPY OF THE FRAME", children=[c["root"]], cid="doc5")), c["root"])
        # a document the vault knows by its own name stays the product
        known = Comp("110-SUB-DAZ", children=[c["root"]], cid="doc3")
        self.assertIs(self.m.asm_root(known, vault), known)

    def test_one_unreadable_component_does_not_stop_the_tree(self):
        class Broken(Comp):
            @property
            def occurrences(self):
                raise RuntimeError("not loaded")

            @occurrences.setter
            def occurrences(self, v):
                pass
        ok = Comp("GOOD")
        nodes, root = self.m.asm_tree(Comp("TOP", children=[Broken("BROKEN"), ok, ok]))
        self.assertEqual(sorted(n["name"] for n in nodes.values()), ["BROKEN", "GOOD", "TOP"])
        self.assertEqual(sorted(q for _, q in nodes[root]["children"]), [1, 2])

    def test_linked_copies_with_one_id_and_other_names_stay_apart(self):
        a, b = Comp("LEFT", cid="same"), Comp("RIGHT", cid="same")
        nodes, root = self.m.asm_tree(Comp("TOP", children=[a, b]))
        self.assertEqual(len(nodes), 3)

    def test_step_export_without_options_is_a_plain_no(self):
        em = types.SimpleNamespace(createSTEPExportOptions=lambda path, comp: None, execute=lambda opts: 1 / 0)
        path = os.path.join(tempfile.mkdtemp(prefix="lc-step-"), "x.step")
        self.assertFalse(self.m.export_step(types.SimpleNamespace(exportManager=em), Comp("X"), path))

    def test_two_components_of_one_name_stay_two_items(self):
        a, b = Comp("BRACKET", cid="a"), Comp("BRACKET", cid="b")
        nodes, root = self.m.asm_tree(Comp("TOP", children=[a, b, b]))
        self.assertEqual(sorted(qty for _, qty in nodes[root]["children"]), [1, 2])
        doc, info = self.m.asm_doc(nodes, root, None)
        self.assertEqual(sorted(i["id"] for i in doc["items"]), ["bracket", "bracket#2", "top"])


class Document(unittest.TestCase):
    def setUp(self):
        self.m = load_addin()
        self.m.sheet_thickness_mm = lambda comp, fp: 1.5
        self.m.body_material_name = lambda body: body.material.name if body is not None and body.material else ""
        self.vault = ro_vault(make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v")))
        design, self.c = model()
        self.nodes, self.root = self.m.asm_tree(design.rootComponent)

    def doc(self, vault="no"):
        return self.m.asm_doc(self.nodes, self.root, self.vault if vault == "yes" else None)

    def test_common_format_with_the_fusion_tree(self):
        doc, info = self.doc()
        self.assertEqual((doc["format"], doc["version"], doc["root"]), ("cad-assembly", 1, "100-frame-sur"))
        self.assertEqual(doc["source"]["cad"], "fusion")
        self.assertEqual(doc["source"]["file"], "100-FRAME-SUR")
        by = {i["id"]: i for i in doc["items"]}
        nut = "hex nut_din_900-din934 m4"
        self.assertEqual(sorted(by), ["100-frame-sur", "101-plate", "110-sub-daz", "120-native", "130-block", nut])
        self.assertEqual(by["100-frame-sur"]["children"], [{"item": "110-sub-daz", "qty": 2}, {"item": nut, "qty": 8},
                                                           {"item": "120-native", "qty": 1}, {"item": "130-block", "qty": 1}])
        self.assertEqual(by["110-sub-daz"]["children"], [{"item": "101-plate", "qty": 3}, {"item": nut, "qty": 1}])

    def test_every_part_is_described_by_fusion(self):
        by = {i["id"]: i for i in self.doc()[0]["items"]}
        native = by["120-native"]
        self.assertEqual((native["kind"], native["material"], native["number"]), ("sheet", "Aluminum 5052", "120"))
        self.assertEqual(native["sheet"], {"thicknessMm": 1.5})
        self.assertEqual(native["massKg"], 0.2)
        self.assertEqual(native["areaM2"], 0.025)
        block = by["130-block"]
        self.assertEqual((block["kind"], block["material"], block["massKg"]), ("other", "Steel", 1.5))
        self.assertEqual((by["101-plate"]["kind"], by["101-plate"]["material"]), ("other", "Steel"))    # a plain solid here
        self.assertEqual(by["hex nut_din_900-din934 m4"]["kind"], "other")
        self.assertEqual((by["110-sub-daz"]["kind"], by["110-sub-daz"]["number"]), ("assembly", "110"))

    def test_the_vault_gives_a_part_its_name_and_nothing_of_its_data(self):
        # the vault window (check in) passes the vault: a part it holds is known under the name the vault has for it,
        # and still described by what Fusion shows - never by what the vault says
        by = {i["id"]: i for i in self.doc(vault="yes")[0]["items"]}
        plate = by["101-plate"]
        self.assertEqual((plate["name"], plate["kind"], plate["material"], plate["number"]), ("101-PLATE", "other", "Steel", "101"))
        for from_the_vault in ("sheet", "threads", "files"):
            self.assertNotIn(from_the_vault, plate)
        nut = by["900-din934 m4"]
        self.assertEqual((nut["name"], nut["kind"]), ("900-DIN934 M4", "other"))
        self.assertEqual(by["100-frame-sur"]["kind"], "assembly")

    def test_a_part_of_fusions_fastener_library_is_bought(self):
        self.c["nut"].isLibraryItem = True
        nut = {i["id"]: i for i in self.doc()[0]["items"]}["hex nut_din_900-din934 m4"]
        self.assertEqual(nut["kind"], "purchased")
        self.assertNotIn("material", nut)

    def test_total_quantities_for_one_product(self):
        doc, _ = self.doc()
        q = self.m.asm_quantities(doc)
        self.assertEqual((q["101-plate"], q["hex nut_din_900-din934 m4"], q["110-sub-daz"], q["100-frame-sur"]), (6, 10, 2, 1))


class PlainSolidThatIsSheet(unittest.TestCase):
    """Whether a plain solid is a sheet part is RouteFab's word: the add-in sends it the STEP of the body and makes the
    body Fusion sheet metal when RouteFab says so. The add-in holds no rule of its own."""
    def setUp(self):
        self.m = load_addin()
        self.m.LOG_PATH = os.path.join(tempfile.mkdtemp(prefix="lc-log-"), "fusion-addin.log")
        self.design = with_sheet_tools(self.m, types.SimpleNamespace())
        self.tmp = tempfile.mkdtemp(prefix="lc-shape-")
        self.exported = []
        self.asked_routefab = []        # the names of the parts RouteFab was asked about
        self.says = {}                  # RouteFab's word by part name; a part not named - "no"

        def export_step(design, comp, path):
            self.exported.append(comp.name)
            with open(path, "w", encoding="utf-8") as f:
                f.write("ISO-10303-21; " + comp.name)
            return True
        self.m.export_step = export_step

        def ask_shape(s, path, name):
            self.asked_routefab.append(name)
            return self.says.get(name, ("no", 0.0))
        self.ask_shape, self.m.ask_shape = self.m.ask_shape, ask_shape

    def comp(self, body, name="101-PLATE"):
        c = Comp(name)
        c.bRepBodies = Coll([body])
        return c

    def nodes(self, *comps):
        return dict(("id:" + c.name + "|" + c.name, {"comp": c, "name": c.name, "children": []}) for c in comps)

    def convert(self, *comps):
        return self.m.convert_plain_sheets({}, self.design, self.nodes(*comps), self.tmp, lambda pct, text: None)

    # --- the question
    def test_the_add_in_holds_no_rule_of_its_own(self):
        for name in ("sheet_shape", "looks_like_sheet", "SHEET_MAX_MM"):
            self.assertFalse(hasattr(self.m, name), name)

    def test_routefab_is_asked_with_the_step_of_the_body(self):
        m, calls = self.m, []
        m.lc_post = lambda s, path, body: calls.append((path, body)) or (200, json.dumps({"shape": "sheet", "thickness": 2, "time_s": 0.3}))
        path = os.path.join(self.tmp, "0.step")
        with open(path, "wb") as f:
            f.write(b"ISO-10303-21; the body")
        self.assertEqual(self.ask_shape({}, path, "101-PLATE"), ("sheet", 2.0))
        self.assertEqual([c[0] for c in calls], ["/shape"])
        self.assertEqual(calls[0][1]["name"], "101-PLATE.step")
        self.assertEqual(base64.b64decode(calls[0][1]["step_b64"]), b"ISO-10303-21; the body")

    def test_what_routefab_can_answer(self):
        path = os.path.join(self.tmp, "0.step")
        with open(path, "wb") as f:
            f.write(b"ISO-10303-21;")
        for status, resp, want in ((200, json.dumps({"shape": "ask", "thickness": 4}), ("ask", 4.0)),
                                   (200, json.dumps({"shape": "no", "thickness": 0}), ("no", 0.0)),
                                   (422, json.dumps({"error": "not a STEP file"}), ("no", 0.0)),      # RouteFab cannot read this body
                                   (413, "{}", ("no", 0.0)),                                        # too large to be asked about
                                   (404, "{}", (None, "HTTP 404")),                                 # a RouteFab that does not know the question
                                   (500, "x", (None, "HTTP 500")),
                                   (0, "timeout", (None, "HTTP 0")),
                                   (200, "not json", (None, "an answer that could not be read")),
                                   (200, json.dumps({"shape": "maybe"}), (None, "an answer that could not be read")),
                                   (None, "", (None, None))):                                       # no RouteFab session: the user was told
            self.m.lc_post = lambda s, p, body, a=(status, resp): a
            self.assertEqual(self.ask_shape({}, path, "X"), want, (status, resp))
        self.assertEqual(self.ask_shape({}, os.path.join(self.tmp, "none.step"), "X"), (None, "the STEP file could not be read"))

    def test_only_a_part_of_one_plain_solid_body_is_asked_about(self):
        surface, already = SheetBody(solid=False), SheetBody()
        already.isSheetMetal = True
        two = Comp("TWO")
        two.bRepBodies = Coll([SheetBody(), SheetBody()])
        bought = self.comp(SheetBody(), "NUT")
        bought.isLibraryItem = True
        unreadable = Comp("OLD")
        del unreadable.bRepBodies                               # a component Fusion tells nothing about
        asm = Comp("ASM", children=[self.comp(SheetBody(), "INSIDE")])
        nodes = self.nodes(self.comp(surface, "SURFACE"), self.comp(already, "ALREADY"), two, bought, unreadable)
        nodes["asm"] = {"comp": asm, "name": "ASM", "children": [("x", 1)]}
        got = self.m.convert_plain_sheets({}, self.design, nodes, self.tmp, lambda pct, text: None)
        self.assertEqual(self.asked_routefab, [])
        self.assertEqual(self.exported, [])
        self.assertEqual((got["done"], got["failed"], got["unasked"], got["stop"], got["steps"]), ([], [], "", False, {}))
        body = SheetBody()
        self.assertIs(self.m.plain_solid(self.comp(body)), body)

    # --- the answers
    def test_what_routefab_takes_for_sheet_becomes_fusion_sheet_metal(self):
        body = SheetBody()
        self.says["101-PLATE"] = ("sheet", 2.0)
        got = self.convert(self.comp(body))
        self.assertEqual(got["done"], ["101-PLATE (2 mm)"])
        self.assertTrue(body.isSheetMetal)
        self.assertEqual(body.converted_with, "Steel (mm)")
        self.assertEqual(body.converted_face.area, 50.0, "the largest flat face is the base")
        self.assertEqual(self.asked_routefab, ["101-PLATE"])

    def test_what_routefab_says_is_not_sheet_is_left_alone(self):
        body = SheetBody()
        got = self.convert(self.comp(body))
        self.assertEqual((got["done"], got["failed"]), ([], []))
        self.assertFalse(body.isSheetMetal)
        self.assertIsNone(body.converted_with)

    def test_the_step_made_for_the_question_is_kept_for_the_sending(self):
        comp = self.comp(SheetBody())
        got = self.convert(comp)
        self.assertEqual(list(got["steps"]), [self.m._comp_uid(comp)])
        with open(list(got["steps"].values())[0], "r", encoding="utf-8") as f:
            self.assertEqual(f.read(), "ISO-10303-21; 101-PLATE")

    def test_what_routefab_cannot_tell_is_decided_by_the_person_once(self):
        class Attrs(dict):
            def itemByName(self, group, name):
                return types.SimpleNamespace(value=self[(group, name)]) if (group, name) in self else None

            def add(self, group, name, value):
                self[(group, name)] = value
        m, asked, answer = self.m, [], [False]
        m.ask_yes_no = lambda text, title="RouteFab": asked.append(text) or answer[0]
        self.says["140-TOOTHS"] = self.says["141-RACK"] = ("ask", 10.0)
        body = SheetBody(size_mm=(100.0, 12.0, 10.0))
        comp = self.comp(body, "140-TOOTHS")
        comp.attributes = Attrs()
        got = self.convert(comp)
        self.assertEqual((got["done"], got["failed"]), ([], []))
        self.assertFalse(body.isSheetMetal)
        self.assertEqual(len(asked), 1)
        self.assertIn("140-TOOTHS", asked[0])
        self.assertIn("10 mm", asked[0])
        self.assertEqual(list(comp.attributes.values()), ["no"])
        self.convert(comp)
        self.assertEqual(len(asked), 1, "not asked again: the design remembers")
        self.assertEqual(self.asked_routefab, ["140-TOOTHS"], "and RouteFab is not asked again about a part the person said no to")
        # another part, the person says yes
        answer[0] = True
        other = SheetBody(size_mm=(100.0, 12.0, 10.0))
        yes = self.comp(other, "141-RACK")
        yes.attributes = Attrs()
        self.assertEqual(self.convert(yes)["done"], ["141-RACK (10 mm)"])
        self.assertTrue(other.isSheetMetal)
        self.assertEqual(list(yes.attributes.values()), ["yes"])

    def test_the_rule_of_fusions_library_goes_by_the_material(self):
        for material, rule in (("Aluminum 5052", "Aluminum (mm)"), ("Stainless Steel AISI 304", "Stainless Steel (mm)"),
                               ("Steel", "Steel (mm)"), ("", "Steel (mm)"), ("Brass", "Steel (mm)")):
            body = SheetBody(material=material)
            self.assertEqual(self.m.make_sheet_metal(self.design, self.comp(body), body), ("done", ""))
            self.assertEqual(body.converted_with, rule, material)

    def test_what_fusion_refuses_to_convert_is_told_with_the_reason(self):
        for converts, why in (("raises", "uniform thickness"), (False, "still not sheet metal")):
            body = SheetBody(converts=converts)
            state, said = self.m.make_sheet_metal(self.design, self.comp(body), body)
            self.assertEqual(state, "failed")
            self.assertIn(why, said)
        self.says["101-PLATE"] = ("sheet", 2.0)
        got = self.convert(self.comp(SheetBody(converts="raises")))
        self.assertEqual((got["done"], got["failed"]), ([], ["101-PLATE: The body is not of uniform thickness"]))

    def test_a_fusion_without_the_conversion_or_without_rules_says_so(self):
        class OldFusionBody(SheetBody):
            convertToSheetMetal = property(lambda self: (_ for _ in ()).throw(AttributeError("no such method")))
        body = OldFusionBody()
        state, said = self.m.make_sheet_metal(self.design, self.comp(body), body)
        self.assertEqual(state, "failed")
        self.assertIn("update Fusion", said)
        self.design.librarySheetMetalRules = Coll()
        body = SheetBody()
        state, said = self.m.make_sheet_metal(self.design, self.comp(body), body)
        self.assertEqual(state, "failed")
        self.assertIn("no sheet metal rules", said)

    def test_a_routefab_that_gives_no_answer_is_asked_once_and_nothing_is_converted(self):
        a, b = SheetBody(), SheetBody()
        self.m.ask_shape = lambda s, path, name: self.asked_routefab.append(name) or (None, "HTTP 404")
        got = self.convert(self.comp(a, "A"), self.comp(b, "B"))
        self.assertEqual(self.asked_routefab, ["A"], "the second part is not asked about")
        self.assertEqual((got["done"], got["failed"], got["unasked"], got["stop"]), ([], [], "HTTP 404", False))
        self.assertFalse(a.isSheetMetal or b.isSheetMetal)

    def test_without_a_routefab_session_the_sending_stops(self):
        self.m.ask_shape = lambda s, path, name: (None, None)
        got = self.convert(self.comp(SheetBody()))
        self.assertTrue(got["stop"])

    # --- the whole sending
    def sent(self, body, says=None, shape_status=200):
        design, c = model()
        c["plate"].bRepBodies = Coll([body])
        w = AsmWorld(dict(LC), design=design)
        with_sheet_tools(w.m, design)
        if says:
            w.shapes["101-PLATE.step"] = says
        w.shape_status = shape_status
        return w.click_send()

    def test_it_is_sent_as_a_sheet_part_with_the_flat_pattern_of_fusion(self):
        w = self.sent(SheetBody(), {"shape": "sheet", "thickness": 2})
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        asked = w.posts("/shape")
        self.assertEqual(sorted(b["name"] for b in asked), ["101-PLATE.step", "130-BLOCK.step", "hex_nut_din_900-DIN934_M4.step"],
                         "every part of one plain solid is asked about, once")
        self.assertEqual(base64.b64decode([b for b in asked if b["name"] == "101-PLATE.step"][0]["step_b64"]), b"ISO-10303-21; 101-PLATE")
        job = w.posts("/job")[0]
        parts = {p["id"]: p for p in job["parts"]}
        self.assertEqual(sorted(parts), ["101-PLATE", "120-NATIVE"])
        self.assertEqual(parts["101-PLATE"]["dxf"], FUSION_DXF)
        self.assertEqual(parts["101-PLATE"]["quantity"], 6)
        plate = [i for i in job["assembly"]["items"] if i["id"] == "101-plate"][0]
        self.assertEqual(plate["kind"], "sheet")
        self.assertIn("Converted to sheet metal in Fusion: 101-PLATE (2 mm)", w.texts("msg")[-1])
        self.assertEqual(w.exported.count("101-PLATE"), 1, "the STEP made for the question is the one that is sent")
        self.assertIn("101-PLATE.step", [b["name"] for b in w.posts("/step")])
        with open(w.log_path, "r", encoding="utf-8") as f:
            log = f.read()
        self.assertIn("\"101-PLATE\": RouteFab says sheet, 2 mm", log)
        self.assertIn("\"101-PLATE\": converted to sheet metal", log)

    def test_what_routefab_does_not_take_for_sheet_goes_as_it_is(self):
        body = SheetBody()
        w = self.sent(body)
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        self.assertFalse(body.isSheetMetal)
        job = w.posts("/job")[0]
        self.assertEqual([p["id"] for p in job["parts"]], ["120-NATIVE"])
        self.assertEqual([i for i in job["assembly"]["items"] if i["id"] == "101-plate"][0]["kind"], "other")
        self.assertNotIn("sheet metal", w.texts("msg")[-1])

    def test_what_fusion_could_not_convert_goes_with_its_step_and_the_user_is_told(self):
        w = self.sent(SheetBody(converts="raises"), {"shape": "sheet", "thickness": 2})
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        self.assertEqual([p["id"] for p in job["parts"]], ["120-NATIVE"])
        self.assertEqual([i for i in job["assembly"]["items"] if i["id"] == "101-plate"][0]["kind"], "other")
        self.assertIn("101-PLATE.step", [b["name"] for b in w.posts("/step")])
        text = w.texts("msg")[-1]
        self.assertIn("A sheet part by RouteFab, but Fusion could not convert it: 101-PLATE: The body is not of uniform thickness", text)
        self.assertNotIn("Converted to sheet metal", text)

    def test_a_routefab_that_does_not_know_the_question_still_gets_the_job(self):
        body = SheetBody()
        w = self.sent(body, {"shape": "sheet", "thickness": 2}, shape_status=404)
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        self.assertEqual(len(w.posts("/shape")), 1, "asked once, not for every part")
        self.assertFalse(body.isSheetMetal)
        self.assertEqual(len(w.posts("/job")), 1)
        self.assertIn("RouteFab did not say which plain solids are sheet parts (HTTP 404)", w.texts("msg")[-1])

    def test_a_model_without_such_parts_is_not_spoken_of(self):
        text = AsmWorld(dict(LC)).click_send().texts("msg")[-1]
        self.assertNotIn("sheet metal", text)
        self.assertNotIn("sheet parts", text)

    def test_a_part_sent_alone_is_converted_too(self):
        comp = PlainPart("101-PLATE v4", "101-PLATE v4")
        comp.bRepBodies = Coll([SheetBody()])
        w = World(LC, comp)
        w.shapes["101-PLATE.step"] = {"shape": "sheet", "thickness": 2}
        w.m.find_sheet_metal = lambda design, allow_solid=False: (comp, None)
        w.m.get_design = lambda: with_sheet_tools(w.m, types.SimpleNamespace())
        w.click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        self.assertEqual([p["id"] for p in job["parts"]], ["101-PLATE"])
        self.assertEqual(job["assembly"]["items"][0]["kind"], "sheet")
        self.assertIn("Converted to sheet metal in Fusion: 101-PLATE (2 mm)", w.texts("msg")[0])


class Drawings(unittest.TestCase):
    """The drawing PDF is made by Fusion from its own drawing: found in Fusion's storage, opened, exported, closed."""
    def setUp(self):
        self.m = load_addin()

    def test_drawings_of_the_design_and_of_the_designs_linked_into_it(self):
        design = saved(model()[0], "100-FRAME-SUR", ["100-FRAME-SUR Drawing"], linked=[("120-NATIVE", ["Sheet for the laser"]), ("130-BLOCK", [])])
        # a linked design is used by the assembly itself too: that one is a design, not a drawing
        design.parentDocument.allDocumentReferences[0].dataFile.parentReferences.append(DataFile("100-FRAME-SUR"))
        got = self.m.fusion_drawings(design)
        self.assertEqual([(d["name"], d["of"]) for d in got], [("100-FRAME-SUR Drawing", "100-FRAME-SUR"), ("Sheet for the laser", "120-NATIVE")])
        self.assertEqual(got[0]["file"].fileExtension, "f2d")

    def test_one_drawing_that_shows_two_designs_is_listed_once(self):
        design = saved(model()[0], "100-FRAME-SUR", linked=[("101-PLATE", ["Both plates"]), ("102-PLATE", ["Both plates"])])
        self.assertEqual([d["name"] for d in self.m.fusion_drawings(design)], ["Both plates"])

    def test_a_design_that_was_never_saved_has_none_and_nothing_fails(self):
        class Unsaved(object):
            isSaved = False
            allDocumentReferences = Coll()

            @property
            def dataFile(self):
                raise RuntimeError("not saved yet")
        self.assertEqual(self.m.fusion_drawings(types.SimpleNamespace(parentDocument=Unsaved())), [])
        self.assertEqual(self.m.fusion_drawings(object()), [])

    def match(self, drawings, names):
        got, loose = self.m.match_drawings([{"name": n, "of": of, "file": n} for n, of in drawings], names)
        return dict((k, v["name"]) for k, v in got.items()), loose

    def test_a_drawing_named_after_a_part_is_the_drawing_of_that_part(self):
        got, loose = self.match([("101-PLATE Drawing", "100-FRAME-SUR"), ("130-block drawing 2", "100-FRAME-SUR"), ("100-FRAME-SUR", "100-FRAME-SUR")],
                                ["100-FRAME-SUR", "101-PLATE", "130-BLOCK"])
        self.assertEqual(got, {"101-PLATE": "101-PLATE Drawing", "130-BLOCK": "130-block drawing 2", "100-FRAME-SUR": "100-FRAME-SUR"})
        self.assertEqual(loose, [])

    def test_the_one_other_drawing_of_a_design_is_the_drawing_of_that_design(self):
        got, loose = self.match([("Sheet for the laser", "120-NATIVE"), ("101-PLATE Drawing", "100-FRAME-SUR"), ("General arrangement", "100-FRAME-SUR")],
                                ["100-FRAME-SUR", "101-PLATE", "120-NATIVE"])
        self.assertEqual(got, {"120-NATIVE": "Sheet for the laser", "101-PLATE": "101-PLATE Drawing", "100-FRAME-SUR": "General arrangement"})
        self.assertEqual(loose, [])

    def test_two_drawings_of_one_design_that_name_no_part_are_nobodys(self):
        got, loose = self.match([("Overview", "100-FRAME-SUR"), ("Details", "100-FRAME-SUR")], ["100-FRAME-SUR", "101-PLATE"])
        self.assertEqual((got, loose), ({}, ["Overview", "Details"]))

    def test_a_part_sent_alone_takes_the_only_drawing_whatever_its_name(self):
        self.assertEqual(self.match([("Laser sheet", "DOC")], ["Bracket"]), ({"Bracket": "Laser sheet"}, []))
        self.assertEqual(self.match([("A", "DOC"), ("B", "DOC")], ["Bracket"]), ({}, ["A", "B"]))

    def fusion(self, open_files=(), is_drawing=True):
        """Stand-ins of the documents of Fusion and of its drawing export; returns the list of what was done."""
        m, did = self.m, []

        class Doc(object):
            def __init__(self, data_file):
                self.dataFile = data_file

                def execute(opts):
                    did.append(("pdf", data_file.name, opts.openPDF))
                    with open(opts.path, "wb") as f:
                        f.write(b"%PDF-1.7")
                    return True
                create = lambda path: types.SimpleNamespace(path=path, openPDF=True)          # noqa: E731
                self.drawing = types.SimpleNamespace(exportManager=types.SimpleNamespace(createPDFExportOptions=create, execute=execute))

            def close(self, save):
                did.append(("close", self.dataFile.name, save))
                return True
        docs = Coll(Doc(f) for f in open_files)

        def open_document(data_file, visible=True):
            did.append(("open", data_file.name))
            return Doc(data_file)
        docs.open = open_document
        m._app = types.SimpleNamespace(documents=docs)
        m.adsk.drawing = types.SimpleNamespace(DrawingDocument=types.SimpleNamespace(cast=lambda d: d if is_drawing else None))
        return did

    def test_the_drawing_is_opened_exported_and_closed_without_saving(self):
        did = self.fusion()
        path = os.path.join(tempfile.mkdtemp(prefix="lc-pdf-"), "x.pdf")
        self.assertTrue(self.m.export_drawing_pdf(DataFile("101-PLATE Drawing", "f2d"), path))
        self.assertEqual(did, [("open", "101-PLATE Drawing"), ("pdf", "101-PLATE Drawing", False), ("close", "101-PLATE Drawing", False)])
        with open(path, "rb") as f:
            self.assertEqual(f.read()[:4], b"%PDF")

    def test_a_drawing_the_person_has_open_is_used_and_stays_open(self):
        drawing = DataFile("101-PLATE Drawing", "f2d")
        did = self.fusion(open_files=[DataFile("100-FRAME-SUR"), drawing])
        path = os.path.join(tempfile.mkdtemp(prefix="lc-pdf-"), "x.pdf")
        self.assertTrue(self.m.export_drawing_pdf(drawing, path))
        self.assertEqual(did, [("pdf", "101-PLATE Drawing", False)])

    def test_what_is_not_a_drawing_gives_no_pdf_and_is_closed_again(self):
        did = self.fusion(is_drawing=False)
        path = os.path.join(tempfile.mkdtemp(prefix="lc-pdf-"), "x.pdf")
        self.assertFalse(self.m.export_drawing_pdf(DataFile("Odd", "f2d"), path))
        self.assertEqual(did, [("open", "Odd"), ("close", "Odd", False)])
        self.assertFalse(os.path.exists(path))

    def test_a_fusion_without_the_drawing_interface_opens_nothing(self):
        did = self.fusion()
        del self.m.adsk.drawing
        self.assertFalse(self.m.export_drawing_pdf(DataFile("X Drawing", "f2d"), os.path.join(tempfile.mkdtemp(prefix="lc-pdf-"), "x.pdf")))
        self.assertEqual(did, [])


class AfterTheCommand(unittest.TestCase):
    """Fusion cannot open or close a document while a command runs: the sending runs right after it."""

    def test_the_work_waits_until_fusion_is_idle(self):
        w = World(LC)
        ran = []
        w.m.run_after_command(lambda: ran.append(w.m._outside_command))
        self.assertEqual(ran, [])
        w.idle()
        self.assertEqual(ran, [True])
        self.assertFalse(w.m._outside_command)

    def test_without_the_custom_event_the_work_runs_at_once_inside_the_command(self):
        m = load_addin()                    # never started: no custom event
        ran = []
        m.run_after_command(lambda: ran.append(m._outside_command))
        self.assertEqual(ran, [False])

    def test_an_event_fusion_does_not_take_does_not_lose_the_work(self):
        w = World(LC)
        w.m._app.fireCustomEvent = lambda event_id, info="": False
        ran = []
        w.m.run_after_command(lambda: ran.append(w.m._outside_command))
        self.assertEqual(ran, [False])
        w.idle()
        self.assertEqual(ran, [False], "and it does not run a second time")

    def test_a_failure_of_the_work_is_shown(self):
        w = World(LC)
        w.m.run_after_command(lambda: 1 / 0)
        w.idle()
        self.assertEqual(len(w.texts("crash")), 1)
        self.assertIn("ZeroDivisionError", w.texts("crash")[0])
        self.assertFalse(w.m._outside_command)

    def test_the_send_button_does_its_work_after_the_command(self):
        w = AsmWorld(dict(LC))
        cmd = w.cmd = Cmd()
        w.m.SendCreatedHandler().notify(types.SimpleNamespace(command=cmd))
        for h in cmd.execute.handlers:
            h.notify(types.SimpleNamespace(command=cmd))
        self.assertEqual(w.posts("/job"), [], "nothing is sent while the command runs")
        w.idle()
        self.assertEqual(len(w.posts("/job")), 1)


class Sending(unittest.TestCase):
    def setUp(self):
        self.vault_dir = make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v"))

    def world(self, extra=None, **kw):
        s = dict(LC)
        s.update({"PDM_VAULT": self.vault_dir})
        s.update(extra or {})
        return AsmWorld(s, **kw).click_send()

    def with_drawings(self, drawings=("100-FRAME-SUR Drawing",), linked=(("120-NATIVE", ["Sheet for the laser"]),)):
        return saved(model()[0], "100-FRAME-SUR", drawings, linked)

    def test_one_click_sends_the_whole_assembly(self):
        w = self.world()
        self.assertEqual(w.texts("crash"), [])
        self.assertEqual(w.texts("err"), [])
        self.assertEqual(w.cmd.commandInputs.added, [], "an assembly gets no window with questions")
        jobs = w.posts("/job")
        self.assertEqual(len(jobs), 1)
        job = jobs[0]
        self.assertEqual((job["number"], job["source"]), ("100-FRAME-SUR", "Fusion"))
        self.assertEqual(job["assembly"]["format"], "cad-assembly")
        self.assertEqual(job["assembly"]["root"], "100-frame-sur")
        self.assertEqual(job["sheet"], {"width": 1250.0, "height": 2500.0, "margin": 5.0})
        self.assertNotIn("odoo", job)
        self.assertEqual(w.opened, [w.JOB_URL])
        self.assertEqual(w.odoo_calls, [])

    # How many bends a sheet metal part has is read on Fusion's flat pattern: one bend line each.
    def _sheet_sent(self, flat, body_faces=14):
        design, c = model()
        c["native"].bRepBodies[0].faces = Coll(range(body_faces))
        if flat is not None:
            c["native"].flatPattern = flat
        w = AsmWorld(dict(LC), design=design).click_send()
        self.assertEqual(w.texts("crash"), [])
        by = {i["id"]: i for i in w.posts("/job")[0]["assembly"]["items"]}
        return by["120-native"]["sheet"]

    def test_bends_of_a_sheet_metal_part_are_counted_on_its_flat_pattern(self):
        def edge(a, b):
            point = lambda p: types.SimpleNamespace(geometry=types.SimpleNamespace(x=p[0], y=p[1], z=p[2]))
            return types.SimpleNamespace(startVertex=point(a), endVertex=point(b))
        # one bend along the top that a slot splits into two pieces, and one bend on each side: 4 pieces, 3 bends
        pieces = [edge((0, 10, 0), (7, 10, 0)), edge((0, 0, 0), (0, 9, 0)), edge((17, 0, 0), (17, 9, 0)), edge((10, 10, 0), (17, 10, 0))]
        flat = types.SimpleNamespace(flatBody=types.SimpleNamespace(faces=Coll(range(6))),
                                     bendLinesBody=types.SimpleNamespace(edges=Coll(pieces)))
        self.assertEqual(self._sheet_sent(flat).get("bends"), 3)

    def test_pieces_of_one_bend_line_are_one_bend(self):
        m = load_addin()
        top = [((0, 10, 0), (7, 10, 0)), ((10, 10, 0), (17, 10, 0)), ((17, 10, 0), (20, 10, 0))]
        self.assertEqual(m.count_bend_lines(top), 1)
        self.assertEqual(m.count_bend_lines(top + [((0, 10.5, 0), (7, 10.5, 0))]), 2, "a parallel line aside is another bend")
        self.assertEqual(m.count_bend_lines(top + [((0, 10, 3), (7, 10, 3))]), 2, "the same line at another height is another bend")
        self.assertEqual(m.count_bend_lines([((0, 0, 0), (3, 3, 0)), ((5, 5, 0), (8, 8, 0)), ((0, 0, 0), (0, 9, 0))]), 2)
        self.assertEqual(m.count_bend_lines([]), 0)

    def test_a_bend_line_drawn_on_both_faces_of_the_sheet_is_one_bend(self):
        # the flat pattern gives every bend line twice: on the top face and, one thickness away, on the bottom face
        m = load_addin()
        top = [((14, 9, 0), (0, 9, 0)), ((-0.2, 8.8, 0), (-0.2, 1, 0)), ((14.2, 1, 0), (14.2, 8.8, 0))]
        bottom = [((a[0], a[1], -0.15), (b[0], b[1], -0.15)) for a, b in top]
        self.assertEqual(m.count_bend_lines(top + bottom, 0.15), 3)
        self.assertEqual(m.count_bend_lines(top + bottom), 6, "without the thickness the two faces cannot be told to be one")
        # a parallel line that is not one thickness away stays another bend
        self.assertEqual(m.count_bend_lines(top + [((14, 9, -0.4), (0, 9, -0.4))], 0.15), 4)

    def test_part_without_bends_says_zero_and_its_bend_lines_are_not_asked_for(self):
        class Flat(object):
            flatBody = types.SimpleNamespace(faces=Coll(range(14)))

            @property
            def bendLinesBody(self):
                raise AssertionError("the bend lines of a flat pattern that equals the body were asked for")
        self.assertEqual(self._sheet_sent(Flat()).get("bends"), 0)

    def test_bends_are_left_out_when_fusion_does_not_say(self):
        self.assertNotIn("bends", self._sheet_sent(None))
        no_body = types.SimpleNamespace(flatBody=None, bendLinesBody=types.SimpleNamespace(edges=Coll(range(4))))
        self.assertNotIn("bends", self._sheet_sent(no_body))

    def test_nothing_is_read_from_the_vault(self):
        # the vault holds 101-PLATE with other data (DC01, 2 mm, threads), a flat pattern, a drawing and a STEP of another CAD
        def sent(vault):
            w = self.world({"PDM_VAULT": vault})
            job = w.posts("/job")[0]
            job["assembly"]["source"].pop("exportedAt")
            return job, [(b["name"], b["b64"]) for b in w.posts("/step")], w.texts("msg")
        with_vault, without = sent(self.vault_dir), sent("")
        self.assertEqual(with_vault, without)
        job, steps, texts = with_vault
        by = {i["id"]: i for i in job["assembly"]["items"]}
        self.assertEqual((by["101-plate"]["kind"], by["101-plate"]["material"]), ("other", "Steel"))
        for from_the_vault in ("sheet", "threads", "files"):
            self.assertNotIn(from_the_vault, by["101-plate"])
        self.assertIn("hex nut_din_900-din934 m4", by)
        self.assertNotIn("drawings", job)
        self.assertEqual(len(steps), 6)
        self.assertNotIn("vault", texts[-1].lower())

    def test_flat_patterns_are_made_by_fusion_and_never_taken_from_the_vault(self):
        # 101-PLATE is a plain solid in Fusion and the vault holds a flat pattern of it made by another CAD:
        # that one is not sent. 120-NATIVE is Fusion sheet metal: Fusion unfolds it.
        w = self.world()
        job = w.posts("/job")[0]
        parts = {p["id"]: p for p in job["parts"]}
        self.assertEqual(sorted(parts), ["120-NATIVE"])
        native = parts["120-NATIVE"]
        self.assertEqual((native["quantity"], native["thicknessMm"], native["material"]), (1, 1.5, "Aluminum 5052"))
        self.assertEqual(native["dxf"], FUSION_DXF)
        self.assertEqual(w.flat_made, ["120-NATIVE"])

    def test_a_sheet_metal_part_gets_its_flat_pattern_and_its_data_from_fusion(self):
        design, c = model()
        c["plate"].bRepBodies = Coll([Body(True, "Steel")])
        w = self.world(design=design)
        parts = {p["id"]: p for p in w.posts("/job")[0]["parts"]}
        self.assertEqual(sorted(parts), ["101-PLATE", "120-NATIVE"])
        plate = parts["101-PLATE"]
        self.assertEqual(plate["dxf"], FUSION_DXF, "made by Fusion, not the file of the vault")
        # thickness and material as Fusion has them (the vault says 2 mm, DC01)
        self.assertEqual((plate["quantity"], plate["thicknessMm"], plate["material"], plate["gas"]), (6, 1.5, "Steel", "O2"))
        self.assertEqual(w.flat_made, ["101-PLATE", "120-NATIVE"])
        self.assertNotIn("No flat pattern", w.texts("msg")[-1])

    def test_a_plain_solid_is_not_a_sheet_part_and_goes_with_its_step(self):
        w = self.world()
        plate = [i for i in w.posts("/job")[0]["assembly"]["items"] if i["id"] == "101-plate"][0]
        self.assertEqual(plate["kind"], "other")
        self.assertIn("101-PLATE.step", [b["name"] for b in w.posts("/step")])
        self.assertNotIn("No flat pattern", w.texts("msg")[-1])

    def test_drawings_are_made_by_fusion_from_its_own_drawings(self):
        w = self.world(design=self.with_drawings())
        job = w.posts("/job")[0]
        self.assertEqual([d["name"] for d in job["drawings"]], ["100-FRAME-SUR.pdf", "120-NATIVE.pdf"])
        self.assertEqual(base64.b64decode(job["drawings"][0]["b64"]), b"%PDF-100-FRAME-SUR Drawing")
        self.assertEqual(w.drawn, ["100-FRAME-SUR Drawing", "Sheet for the laser"])

    def test_the_design_is_in_front_again_after_the_drawings(self):
        design = self.with_drawings()
        w = AsmWorld(dict(LC), design=design)
        export = w.m.export_drawing_pdf

        def opening(data_file, path):
            design.parentDocument.isActive = False        # Fusion shows the drawing it opens
            return export(data_file, path)
        w.m.export_drawing_pdf = opening
        w.click_send()
        self.assertTrue(design.parentDocument.isActive)
        self.assertEqual(design.parentDocument.activated, 1)

    def test_drawings_that_fit_no_part_are_named_with_the_way_out(self):
        w = self.world(design=self.with_drawings(drawings=("Overview", "Details"), linked=()))
        self.assertNotIn("drawings", w.posts("/job")[0])
        self.assertEqual(w.drawn, [])
        text = w.texts("msg")[-1]
        self.assertIn("Overview, Details", text)
        self.assertIn("Name a drawing after its part", text)

    def test_a_drawing_fusion_cannot_export_does_not_stop_the_rest(self):
        w = AsmWorld(dict(LC), design=self.with_drawings())
        export = w.m.export_drawing_pdf

        def picky(data_file, path):
            if data_file.name.startswith("100"):
                raise RuntimeError("the drawing is broken")
            return export(data_file, path)
        w.m.export_drawing_pdf = picky
        w.click_send()
        self.assertEqual(w.texts("crash"), [])
        self.assertEqual([d["name"] for d in w.posts("/job")[0]["drawings"]], ["120-NATIVE.pdf"])
        self.assertIn("100-FRAME-SUR (drawing not exported)", w.texts("msg")[-1])

    def test_inside_a_command_no_drawing_is_opened_and_the_user_is_told(self):
        w = AsmWorld(dict(LC), design=self.with_drawings())
        w.m._later_event = None             # Fusion gave no custom event: the sending runs inside the command
        w.click_send()
        self.assertEqual(w.drawn, [])
        self.assertEqual(w.opened, [w.JOB_URL])
        self.assertNotIn("drawings", w.posts("/job")[0])
        self.assertIn("100-FRAME-SUR (drawing not exported", w.texts("msg")[-1])

    def test_step_of_every_item_is_exported_by_fusion(self):
        w = self.world()
        steps = {b["name"]: base64.b64decode(b["b64"]).decode() for (meth, url, b) in w.http_calls if url.endswith("/job/JOB123/step")}
        self.assertEqual(sorted(steps), ["100-FRAME-SUR.step", "101-PLATE.step", "110-SUB-DAZ.step", "120-NATIVE.step", "130-BLOCK.step",
                                         "hex nut_din_900-DIN934 M4.step"])
        for text in steps.values():
            self.assertTrue(text.startswith("ISO-10303-21"), "exported by Fusion, not the file of the vault")
        self.assertEqual(sorted(w.exported), ["100-FRAME-SUR v2", "101-PLATE", "110-SUB-DAZ", "120-NATIVE", "130-BLOCK", "hex nut_din_900-DIN934 M4"])

    def test_a_part_of_fusions_fastener_library_is_bought_and_gets_no_step(self):
        design, c = model()
        c["nut"].isLibraryItem = True
        w = self.world(design=design)
        nut = [i for i in w.posts("/job")[0]["assembly"]["items"] if i["id"].startswith("hex nut")][0]
        self.assertEqual(nut["kind"], "purchased")
        self.assertNotIn("hex nut_din_900-DIN934 M4", w.exported)
        self.assertEqual(len(w.exported), 5)

    def test_step_export_can_be_switched_off(self):
        w = self.world({"EXPORT_STEP": False})
        names = sorted(b["name"] for (meth, url, b) in w.http_calls if url.endswith("/step"))
        self.assertEqual(names, [])
        # the plain solids are still exported once each: RouteFab is asked whether they are sheet parts
        self.assertEqual(sorted(w.exported), ["101-PLATE", "130-BLOCK", "hex nut_din_900-DIN934 M4"])
        self.assertEqual(len(w.posts("/shape")), 3)

    def test_summary_tells_what_went(self):
        text = self.world(design=self.with_drawings()).texts("msg")[-1]
        for said in ("100-FRAME-SUR", "6 items", "1 flat patterns", "2 drawings", "6 STEP"):
            self.assertIn(said, text)
        self.assertNotIn("vault", text.lower())

    def test_wrapped_assembly_is_sent_as_the_same_product(self):
        design, c = model()
        c["root"].name = "100-FRAME-SUR"
        wrapped = types.SimpleNamespace(rootComponent=Comp("100-FRAME-SUR v1", children=[c["root"]], cid="doc"))
        w = AsmWorld(dict(LC, PDM_VAULT=self.vault_dir), design=wrapped).click_send()
        job = w.posts("/job")[0]
        self.assertEqual(job["number"], "100-FRAME-SUR")
        root = [i for i in job["assembly"]["items"] if i["id"] == job["assembly"]["root"]][0]
        self.assertEqual(len(root["children"]), 4)
        self.assertEqual(len(job["assembly"]["items"]), 6)
        self.assertEqual(sorted(p["id"] for p in job["parts"]), ["120-NATIVE"])

    def test_log_tells_what_fusion_showed(self):
        w = self.world()
        with open(w.log_path, "r", encoding="utf-8") as f:
            text = f.read()
        self.assertIn("assembly send: document \"100-FRAME-SUR v2\", product \"100-FRAME-SUR\", 6 components", text)
        self.assertIn("\"hex nut_din_900-DIN934 M4\" (other)", text)
        self.assertIn("\"120-NATIVE\" (sheet)", text)
        self.assertIn("job JOB123: 1 flat patterns, 0 drawings, 6 of 6 STEP", text)
        self.assertNotIn("vault", text.lower())
        self.assertNotIn("secret-key", text)
        self.assertNotIn("odoo-key", text)

    def test_log_keeps_the_error_when_the_sending_breaks(self):
        w = AsmWorld(dict(LC, PDM_VAULT=self.vault_dir))

        def boom(root):
            raise RuntimeError("tree failed")
        w.m.asm_tree = boom
        w.click_send()
        self.assertEqual(len(w.texts("crash")), 1)
        with open(w.log_path, "r", encoding="utf-8") as f:
            text = f.read()
        self.assertIn("assembly send failed", text)
        self.assertIn("RuntimeError: tree failed", text)

    def test_odoo_access_travels_with_the_job_only_when_set(self):
        s = dict(ODOO)
        job = self.world(s).posts("/job")[0]
        self.assertEqual(job["odoo"], {"url": "https://x.odoo.com", "apiKey": "odoo-key"})
        s["SEND_ODOO_FROM_APP"] = False
        self.assertNotIn("odoo", self.world(s).posts("/job")[0])

    def test_no_routefab_key_no_sending(self):
        w = AsmWorld({"PDM_VAULT": self.vault_dir}).click_send()
        self.assertEqual(w.posts("/job"), [])
        self.assertEqual(w.settings_opened, 1)

    def test_server_refusal_is_shown_and_nothing_opens(self):
        w = AsmWorld(dict(LC, PDM_VAULT=self.vault_dir))
        w.job_status, w.job_resp = 400, json.dumps({"error": "bad assembly"})
        w.click_send()
        self.assertEqual(w.opened, [])
        self.assertIn("bad assembly", w.texts("err")[-1])

    def test_failed_step_upload_does_not_stop_the_sending(self):
        w = AsmWorld(dict(LC, PDM_VAULT=self.vault_dir), step_status=500).click_send()
        self.assertEqual(w.opened, [w.JOB_URL])
        self.assertIn("0 STEP", w.texts("msg")[-1])
        self.assertIn("could not be uploaded", w.texts("msg")[-1])

    def test_fusion_failure_on_one_part_does_not_stop_the_rest(self):
        w = AsmWorld(dict(LC, PDM_VAULT=self.vault_dir))

        def broken(design, comp, path):
            raise RuntimeError("export failed")
        w.m.export_step = broken
        w.m.ensure_flat_pattern = broken
        w.click_send()
        self.assertEqual(w.texts("crash"), [])
        job = w.posts("/job")[0]
        self.assertEqual(job["parts"], [])
        self.assertEqual(w.opened, [w.JOB_URL])
        text = w.texts("msg")[-1]
        self.assertIn("No flat pattern for 1 sheet part(s): 120-NATIVE", text)
        self.assertIn("Fusion could not unfold", text)
        self.assertIn("130-BLOCK (STEP export failed)", text)


class SinglePartGoesTheSameRoad(unittest.TestCase):
    """The Fusion road is the same as in the SolidWorks add-in: there a single part is the product and
    its only part: the same data, drawing and STEP as when a whole assembly is sent."""
    def setUp(self):
        self.vault_dir = make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v"))

    def test_a_part_document_is_sent_as_the_product_and_its_only_part(self):
        w = World(LC).click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        self.assertEqual(job["assembly"]["format"], "cad-assembly")
        self.assertEqual(len(job["assembly"]["items"]), 1)
        self.assertEqual(len(job["parts"]), 1)
        self.assertEqual(w.exported, ["Bracket v3"], "the STEP is exported by Fusion")

    def test_a_part_the_vault_holds_is_still_read_from_fusion(self):
        w = World(dict(LC, PDM_VAULT=self.vault_dir), PartComp("101-PLATE v4", "101-PLATE v4")).click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        item = job["assembly"]["items"][0]
        # the vault says DC01, 2 mm, M4 x2: Fusion says Steel, 2.0 mm and shows no threads
        self.assertEqual((item["name"], item["kind"], item["number"], item["material"]), ("101-PLATE", "sheet", "101", "Steel"))
        self.assertNotIn("threads", item)
        self.assertEqual(job["parts"][0]["dxf"], FUSION_DXF, "the flat pattern Fusion made, not the file of the vault")
        self.assertNotIn("drawings", job, "the drawing of the vault is not sent")
        steps = w.posts("/step")
        self.assertEqual([(b["name"], base64.b64decode(b["b64"])) for b in steps], [("101-PLATE.step", b"ISO-10303-21; 101-PLATE v4")])
        self.assertEqual(w.exported, ["101-PLATE v4"], "the STEP is exported by Fusion, not taken from the vault")

    def test_a_plain_solid_goes_with_its_step_and_without_a_flat_pattern(self):
        comp = PlainPart("101-PLATE v4", "101-PLATE v4")
        w = World(dict(LC, PDM_VAULT=self.vault_dir), comp)
        w.m.find_sheet_metal = lambda design, allow_solid=False: (comp, None)
        w.click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        self.assertEqual(job["parts"], [], "the flat pattern of the vault was made by another CAD: it is not sent")
        self.assertEqual(job["assembly"]["items"][0]["kind"], "other", "not sheet metal in Fusion, whatever the vault says")
        self.assertEqual([b["name"] for b in w.posts("/step")], ["101-PLATE.step"])

    def test_the_drawing_of_a_part_sent_alone_is_made_by_fusion(self):
        design = saved(types.SimpleNamespace(), "Bracket holder", ["Laser sheet"])
        w = World(LC)
        w.m.get_design = lambda: design
        w.click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        self.assertEqual([d["name"] for d in w.posts("/job")[0]["drawings"]], ["Bracket.pdf"])
        self.assertEqual(w.drawn, ["Laser sheet"])
        self.assertIn("1 drawing", w.texts("msg")[0])

    def test_the_holes_come_from_the_model_in_fusion(self):
        from test_model_holes import countersunk, tapped, thread
        comp = PartComp("130-BLOCK", "130-BLOCK")
        faces = tapped(0.165, 0.0, 0.0) + countersunk(3.0, 0.0) + countersunk(5.0, 0.0)
        comp.bRepBodies = Coll([types.SimpleNamespace(isSheetMetal=True, material=None, faces=Coll(faces))])
        comp.features = types.SimpleNamespace(threadFeatures=Coll([thread("M4x0.7", faces[:2])]))
        item = World(LC, comp).click_send().posts("/job")[0]["assembly"]["items"][0]
        self.assertEqual(item["threads"], [{"size": "M4", "count": 1}])
        self.assertEqual(item["countersinks"], 2)

    def test_the_quantity_of_the_settings_still_counts(self):
        w = World(dict(LC, QUANTITY=5)).click_send()
        self.assertEqual(w.posts("/job")[0]["parts"][0]["quantity"], 5)

    def test_the_message_speaks_of_a_part(self):
        text = World(LC).click_send().texts("msg")[0]
        self.assertIn("the part Bracket", text)
        self.assertNotIn("assembly", text)
        self.assertNotIn("Odoo", text)

    def test_the_send_dialog_with_odoo_leads_to_the_same_road(self):
        w = World(dict(LC, **ODOO)).click_send()
        both = [n for (n, sel) in w.cmd.commandInputs.radio["action"] if n.startswith("Send to RouteFab and Odoo")][0]
        del w.odoo_calls[:]
        w.confirm(both, "New product (no template)")
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        self.assertEqual(job["odoo"]["url"], ODOO["ODOO_URL"])
        self.assertIn("assembly", job)
        self.assertEqual(w.odoo_calls, [], "the Odoo product is created by RouteFab, not by the add-in - as when an assembly is sent")
        self.assertIn("Odoo", w.texts("msg")[0])

    def test_files_straight_to_odoo_stay_as_they_were(self):
        w = World(dict(LC, **ODOO)).click_send()
        files = [n for (n, sel) in w.cmd.commandInputs.radio["action"] if n.startswith("Send files")][0]
        w.confirm(files, "New product (no template)")
        self.assertEqual(w.posts("/job"), [])

    def test_a_quote_without_the_browser_stays_as_it_was(self):
        w = World(dict(LC, OPEN_APP=False)).click_send()
        self.assertEqual(w.posts("/job"), [])
        self.assertEqual(len(w.posts("/quote")), 1)


if __name__ == "__main__":
    unittest.main(verbosity=1)
