# -*- coding: utf-8 -*-
"""Tests of the Fusion add-in: sending an assembly and reading the vault, without Fusion.

The Fusion model is made of plain stand-in objects (a component, its occurrences, bodies); the vault is a real folder
in a temporary place, in the format the vault itself writes; the network and the windows are stand-ins (as in test_lasercam_addin.py).
Run (from LaserCAM/):  python fusion/test_assembly_send.py
"""
import base64
import json
import os
import sys
import tempfile
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from test_lasercam_addin import LC, ODOO, World, load_addin   # noqa: E402
from test_lasercam_addin import Comp as PartComp               # noqa: E402  (one sheet metal part)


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


def make_vault(folder):
    """The vault on disk: 100 (2 x 110, 8 x 900), 110 (3 x 101, 2 x 900), 101 with all its files, 900 is bought."""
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


class VaultReading(unittest.TestCase):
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

    def test_no_vault_is_not_an_error(self):
        self.assertIsNone(self.m.vault_open(""))
        self.assertIsNone(self.m.vault_open(os.path.join(self.dir, "nothing-here")))
        bad = tempfile.mkdtemp(prefix="lc-bad-")
        with open(os.path.join(bad, "vault.json"), "w") as f:
            f.write("{not json")
        self.assertIsNone(self.m.vault_open(bad))

    def test_item_is_found_under_fusion_spellings(self):
        v = self.m.vault_open(self.dir)
        self.assertEqual(self.m.vault_item(v, "101-PLATE v4")["name"], "101-PLATE")
        self.assertEqual(self.m.vault_item(v, "101-plate:1")["item"]["sheet"]["thicknessMm"], 2)
        self.assertIsNone(self.m.vault_item(v, "555-UNKNOWN"))

    def test_library_part_from_step_is_found_by_the_end_of_its_name(self):
        # SolidWorks writes a Toolbox part into STEP as "<library file>_<size>": the vault knows it by the size
        v = self.m.vault_open(self.dir)
        self.assertEqual(self.m.vault_item(v, "hex nut_din_900-DIN934 M4")["name"], "900-DIN934 M4")
        self.assertIsNone(self.m.vault_item(v, "hex nut_din_900-DIN934 M5"))

    def test_file_path_or_empty(self):
        v = self.m.vault_open(self.dir)
        rec = self.m.vault_item(v, "101-PLATE")
        self.assertTrue(self.m.vault_file(v, rec, "dxf").endswith(os.path.join("101-PLATE", "r001", "101-PLATE.dxf")))
        self.assertTrue(os.path.isfile(self.m.vault_file(v, rec, "pdf")))
        self.assertEqual(self.m.vault_file(v, self.m.vault_item(v, "900-DIN934 M4"), "step"), "")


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

    def test_unnamed_document_around_a_product_of_the_vault_is_skipped_too(self):
        # an unsaved import: the document is "Untitled", the one component inside is the product the vault knows
        design, c = model()
        c["root"].name = "100-FRAME-SUR"
        vault = self.m.vault_open(make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v")))
        doc_root = Comp("Untitled", children=[c["root"]], cid="doc")
        self.assertIs(self.m.asm_root(doc_root, vault), c["root"])
        self.assertIs(self.m.asm_root(doc_root, None), doc_root)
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
        self.vault = self.m.vault_open(make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v")))
        design, self.c = model()
        self.nodes, self.root = self.m.asm_tree(design.rootComponent)

    def doc(self, vault="yes"):
        return self.m.asm_doc(self.nodes, self.root, self.vault if vault == "yes" else None)

    def test_common_format_with_the_fusion_tree(self):
        doc, info = self.doc()
        self.assertEqual((doc["format"], doc["version"], doc["root"]), ("lasercam-assembly", 1, "100-frame-sur"))
        self.assertEqual(doc["source"]["cad"], "fusion")
        self.assertEqual(doc["source"]["file"], "100-FRAME-SUR")
        by = {i["id"]: i for i in doc["items"]}
        self.assertEqual(sorted(by), ["100-frame-sur", "101-plate", "110-sub-daz", "120-native", "130-block", "900-din934 m4"])
        self.assertEqual(by["100-frame-sur"]["children"], [{"item": "110-sub-daz", "qty": 2}, {"item": "900-din934 m4", "qty": 8},
                                                           {"item": "120-native", "qty": 1}, {"item": "130-block", "qty": 1}])
        self.assertEqual(by["110-sub-daz"]["children"], [{"item": "101-plate", "qty": 3}, {"item": "900-din934 m4", "qty": 1}])

    def test_part_data_comes_from_the_vault_when_the_part_is_there(self):
        by = {i["id"]: i for i in self.doc()[0]["items"]}
        plate = by["101-plate"]
        self.assertEqual((plate["kind"], plate["number"], plate["material"], plate["name"]), ("sheet", "101", "DC01", "101-PLATE"))
        self.assertEqual(plate["sheet"], {"thicknessMm": 2, "bends": 1})
        self.assertEqual(plate["threads"], [{"size": "M4", "count": 2}])
        self.assertEqual(plate["files"], {"step": "101-PLATE.step", "dxf": "101-PLATE.dxf", "pdf": "101-PLATE.pdf"})
        nut = by["900-din934 m4"]
        self.assertEqual((nut["kind"], nut["name"], nut["number"]), ("purchased", "900-DIN934 M4", "900"))
        self.assertEqual((by["100-frame-sur"]["kind"], by["100-frame-sur"]["number"]), ("assembly", "100"))

    def test_part_outside_the_vault_is_described_by_fusion(self):
        by = {i["id"]: i for i in self.doc()[0]["items"]}
        native = by["120-native"]
        self.assertEqual((native["kind"], native["material"], native["number"]), ("sheet", "Aluminum 5052", "120"))
        self.assertEqual(native["sheet"], {"thicknessMm": 1.5})
        self.assertEqual(native["massKg"], 0.2)
        self.assertEqual(native["areaM2"], 0.025)
        block = by["130-block"]
        self.assertEqual((block["kind"], block["material"], block["massKg"]), ("other", "Steel", 1.5))

    def test_without_a_vault_everything_is_from_fusion(self):
        by = {i["id"]: i for i in self.doc(vault="no")[0]["items"]}
        self.assertEqual(by["101-plate"]["kind"], "other")
        self.assertEqual(by["101-plate"]["material"], "Steel")
        self.assertEqual(by["hex nut_din_900-din934 m4"]["kind"], "other")
        self.assertEqual(by["110-sub-daz"]["kind"], "assembly")

    def test_total_quantities_for_one_product(self):
        doc, _ = self.doc()
        q = self.m.asm_quantities(doc)
        self.assertEqual((q["101-plate"], q["900-din934 m4"], q["110-sub-daz"], q["100-frame-sur"]), (6, 10, 2, 1))

    def test_difference_from_the_vault_is_told(self):
        doc, info = self.doc()
        lines = self.m.asm_vault_diff(doc, info)
        text = "\n".join(lines)
        self.assertEqual(len(lines), 2)
        self.assertIn("110-SUB-DAZ", text)
        self.assertIn("900-DIN934 M4: 1 here, 2 in the vault", text)
        self.assertIn("120-NATIVE: 1 here, not in the vault", text)
        self.assertNotIn("101-PLATE", text)


class Sending(unittest.TestCase):
    def setUp(self):
        self.vault_dir = make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v"))

    def world(self, extra=None, **kw):
        s = dict(LC)
        s.update({"PDM_VAULT": self.vault_dir})
        s.update(extra or {})
        return AsmWorld(s, **kw).click_send()

    def test_one_click_sends_the_whole_assembly(self):
        w = self.world()
        self.assertEqual(w.texts("crash"), [])
        self.assertEqual(w.texts("err"), [])
        self.assertEqual(w.cmd.commandInputs.added, [], "an assembly gets no window with questions")
        jobs = w.posts("/job")
        self.assertEqual(len(jobs), 1)
        job = jobs[0]
        self.assertEqual((job["number"], job["source"]), ("100-FRAME-SUR", "Fusion"))
        self.assertEqual(job["assembly"]["format"], "lasercam-assembly")
        self.assertEqual(job["assembly"]["root"], "100-frame-sur")
        self.assertEqual(job["sheet"], {"width": 1250.0, "height": 2500.0, "margin": 5.0})
        self.assertNotIn("odoo", job)
        self.assertEqual(w.opened, [w.JOB_URL])
        self.assertEqual(w.odoo_calls, [])

    def test_flat_patterns_vault_first_then_fusion(self):
        job = self.world().posts("/job")[0]
        parts = {p["id"]: p for p in job["parts"]}
        self.assertEqual(sorted(parts), ["101-PLATE", "120-NATIVE"])
        plate = parts["101-PLATE"]
        self.assertEqual((plate["quantity"], plate["thicknessMm"], plate["material"], plate["gas"]), (6, 2, "DC01", "O2"))
        self.assertTrue(plate["dxf"].startswith("0\nSECTION"))
        native = parts["120-NATIVE"]
        self.assertEqual((native["quantity"], native["thicknessMm"], native["material"]), (1, 1.5, "Aluminum 5052"))

    def test_fusion_makes_a_flat_pattern_only_where_the_vault_has_none(self):
        w = self.world()
        self.assertEqual(w.flat_made, ["120-NATIVE"])

    def test_drawings_from_the_vault(self):
        job = self.world().posts("/job")[0]
        names = sorted(d["name"] for d in job["drawings"])
        self.assertEqual(names, ["100-FRAME-SUR.pdf", "101-PLATE.pdf"])
        self.assertEqual(base64.b64decode(job["drawings"][0]["b64"])[:4], b"%PDF")

    def test_step_files_vault_first_then_exported_and_never_for_purchased(self):
        w = self.world()
        steps = {b["name"]: base64.b64decode(b["b64"]).decode() for (meth, url, b) in w.http_calls if url.endswith("/job/JOB123/step")}
        self.assertEqual(sorted(steps), ["100-FRAME-SUR.step", "101-PLATE.step", "110-SUB-DAZ.step", "120-NATIVE.step", "130-BLOCK.step"])
        self.assertEqual(steps["101-PLATE.step"], "STEP-101")
        self.assertTrue(steps["130-BLOCK.step"].startswith("ISO-10303-21"))
        self.assertEqual(sorted(w.exported), ["120-NATIVE", "130-BLOCK"])

    def test_step_export_can_be_switched_off(self):
        w = self.world({"EXPORT_STEP": False})
        names = sorted(b["name"] for (meth, url, b) in w.http_calls if url.endswith("/step"))
        self.assertEqual(names, [])
        self.assertEqual(w.exported, [])

    def test_summary_tells_what_went_and_what_differs(self):
        w = self.world()
        text = w.texts("msg")[-1]
        self.assertIn("100-FRAME-SUR", text)
        self.assertIn("2 flat patterns", text)
        self.assertIn("2 drawings", text)
        self.assertIn("5 STEP", text)
        self.assertIn("4 of 6 items", text)
        self.assertIn("900-DIN934 M4: 1 here, 2 in the vault", text)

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
        self.assertEqual(sorted(p["id"] for p in job["parts"]), ["101-PLATE", "120-NATIVE"])

    def test_log_tells_what_fusion_showed_and_what_the_vault_knew(self):
        w = self.world()
        with open(w.log_path, "r", encoding="utf-8") as f:
            text = f.read()
        self.assertIn("assembly send: document \"100-FRAME-SUR v2\", product \"100-FRAME-SUR\", 6 components", text)
        self.assertIn("\"hex nut_din_900-DIN934 M4\" -> vault \"900-DIN934 M4\" (purchased)", text)
        self.assertIn("\"130-BLOCK\" -> not in the vault (other)", text)
        self.assertIn("job JOB123: 2 flat patterns, 2 drawings, 5 of 5 STEP", text)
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

    def test_without_a_vault_setting_fusion_alone_is_enough(self):
        w = self.world({"PDM_VAULT": ""})
        job = w.posts("/job")[0]
        self.assertEqual([p["id"] for p in job["parts"]], ["120-NATIVE"])
        self.assertNotIn("drawings", job)
        self.assertEqual(sorted(w.exported), ["100-FRAME-SUR v2", "101-PLATE", "110-SUB-DAZ", "120-NATIVE", "130-BLOCK", "hex nut_din_900-DIN934 M4"])
        self.assertIn("No vault", w.texts("msg")[-1])

    def test_no_lasercam_key_no_sending(self):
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
        self.assertEqual([p["id"] for p in job["parts"]], ["101-PLATE"])
        self.assertEqual(w.opened, [w.JOB_URL])
        self.assertIn("120-NATIVE", w.texts("msg")[-1])


class SinglePartGoesTheSameRoad(unittest.TestCase):
    """The Fusion road is the same as in the SolidWorks add-in: there a single part is the product and
    its only part: the same data, drawing and STEP as when a whole assembly is sent."""
    def setUp(self):
        self.vault_dir = make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v"))

    def test_a_part_document_is_sent_as_the_product_and_its_only_part(self):
        w = World(LC).click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        self.assertEqual(job["assembly"]["format"], "lasercam-assembly")
        self.assertEqual(len(job["assembly"]["items"]), 1)
        self.assertEqual(len(job["parts"]), 1)
        self.assertEqual(w.exported, ["Bracket v3"], "STEP from Fusion when the vault does not know the part")

    def test_a_part_of_the_vault_takes_its_data_and_files_from_there(self):
        w = World(dict(LC, PDM_VAULT=self.vault_dir), PartComp("101-PLATE v4", "101-PLATE v4")).click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        job = w.posts("/job")[0]
        item = job["assembly"]["items"][0]
        self.assertEqual((item["name"], item["kind"], item["number"], item["material"]), ("101-PLATE", "sheet", "101", "DC01"))
        self.assertEqual(item["threads"], [{"size": "M4", "count": 2}])
        self.assertEqual(job["parts"][0]["dxf"], "0\nSECTION\n0\nEOF\n", "the flat pattern from the vault")
        self.assertEqual([d["name"] for d in job["drawings"]], ["101-PLATE.pdf"])
        steps = w.posts("/step")
        self.assertEqual([(b["name"], base64.b64decode(b["b64"])) for b in steps], [("101-PLATE.step", b"STEP-101")])
        self.assertEqual(w.exported, [], "the STEP of the vault - Fusion exports nothing")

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
        self.assertEqual(w.odoo_calls, [], "the Odoo product is created by LaserCAM, not by the add-in - as when an assembly is sent")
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
