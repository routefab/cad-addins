# -*- coding: utf-8 -*-
"""Tests of the vault window of the Fusion add-in: what each button does to the vault and to the working folder.

Fusion itself is not here: the active design, the import of a file and the export of the model are stand-ins.
Everything else is the add-in's real code on a real vault folder.

    python fusion/test_vault_window.py
"""
import importlib.util
import json
import os
import stat
import sys
import tempfile
import types
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ADDIN = os.path.join(HERE, "RouteFab", "RouteFab.py")


class Coll(list):
    @property
    def count(self):
        return len(self)

    def item(self, i):
        return self[i]


class Occ(object):
    def __init__(self, comp):
        self.component = comp


class Comp(object):
    def __init__(self, name, children=()):
        self.name = name
        self.id = "id:" + name
        self.partNumber = name
        self.occurrences = Coll(Occ(c) for c in children)
        self.bRepBodies = Coll() if children else Coll([object()])


class Attrs(object):
    def __init__(self):
        self.values = {}

    def add(self, group, name, value):
        self.values[(group, name)] = value
        return types.SimpleNamespace(value=value)

    def itemByName(self, group, name):
        v = self.values.get((group, name))
        return None if v is None else types.SimpleNamespace(value=v)


def design_of(root):
    return types.SimpleNamespace(rootComponent=root, attributes=Attrs())


def load_addin():
    adsk = types.ModuleType("adsk")
    core = types.ModuleType("adsk.core")
    fusion = types.ModuleType("adsk.fusion")
    for name in ("CommandEventHandler", "CommandCreatedEventHandler", "InputChangedEventHandler", "HTMLEventHandler"):
        setattr(core, name, type(name, (object,), {}))
    adsk.core, adsk.fusion = core, fusion
    sys.modules["adsk"], sys.modules["adsk.core"], sys.modules["adsk.fusion"] = adsk, core, fusion
    spec = importlib.util.spec_from_file_location("routefab_addin_vault_window", ADDIN)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def write(path, text):
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)
    return path


def read(path):
    with open(path, "r", encoding="utf-8") as f:
        return f.read()


class Base(unittest.TestCase):
    def setUp(self):
        self.m = m = load_addin()
        self.V = m.lcvault
        self.dir = tempfile.mkdtemp(prefix="vault-window-")
        self.vault_dir = os.path.join(self.dir, "vault")
        self.work = os.path.join(self.dir, "work")
        self.settings = dict(m.DEFAULTS, PDM_VAULT=self.vault_dir, PDM_WORKDIR=self.work)
        m.load_settings = lambda: dict(self.settings)
        m.LOG_PATH = os.path.join(self.dir, "addin.log")
        self.me = {"user": "ana", "machine": "PC-1"}
        m.lcvault.who_am_i = lambda: dict(self.me)
        vault = self.V.open_vault(self.vault_dir, create=True, name="Shop vault")
        f = lambda name, text: write(os.path.join(self.dir, name), text)
        self.V.checkin(vault, [
            {"name": "100-FRAME-SUR", "item": {"kind": "assembly", "name": "100-FRAME-SUR", "number": "100"},
             "children": [{"name": "101-PLATE", "qty": 2}, {"name": "Washer M4", "qty": 4}],
             "files": {"step": f("asm.step", "STEP-ASM"), "pdf": f("asm.pdf", "%PDF-asm")}},
            {"name": "101-PLATE", "item": {"kind": "sheet", "name": "101-PLATE", "number": "101", "material": "DC01", "sheet": {"thicknessMm": 2}},
             "files": {"step": f("p.step", "STEP-P"), "dxf": f("p.dxf", "DXF-1")}},
            {"name": "Washer M4", "item": {"kind": "purchased", "name": "Washer M4"}},
        ], by="importer", at="2026-11-25T08:00:00Z", note="first")
        # stand-ins for Fusion
        self.design = None
        self.imported = []
        self.exports = []
        self.started = []
        m.pdm_design = lambda: self.design

        def fake_import(path, kind):
            self.imported.append((os.path.basename(path), kind, read(path)))
            plate, washer = Comp("101-PLATE"), Comp("lib_Washer M4")
            self.design = design_of(Comp("Untitled", [Comp("100-FRAME-SUR", [plate, plate, washer, washer, washer, washer])]))
            return self.design
        m.pdm_import_document = fake_import

        def fake_export(design, root, step_path, f3d_path):
            self.exports.append(root.name)
            write(step_path, "STEP of " + root.name + " #%d" % len(self.exports))
            write(f3d_path, "F3D #%d" % len(self.exports))
            return {"step": step_path, "f3d": f3d_path}
        m.pdm_export_model = fake_export
        m.pdm_start_file = lambda path: self.started.append(path)
        self.cloud = []                              # what Fusion was asked to save in its own storage
        self.real_cloud_save = m.pdm_cloud_save
        m.pdm_cloud_save = lambda design, name, text: (self.cloud.append((name, text)), "Saved in Fusion too.")[1]
        m.pdm_cad_version = lambda: "2.0.19"

    def staff(self):
        """Users are set up (in the Connector): vytas administers, ana and ben are users; two projects; ana writes
        in "Stands", where the product and its plate are put."""
        vault = self.V.open_vault(self.vault_dir)
        user = lambda name, admin=False: {"name": name, "fullName": "", "admin": admin, "groups": []}
        vault["index"]["admin"] = {"users": {"vytas": user("vytas", True), "ana": user("ana"), "ben": user("ben")}, "groups": [],
                                   "access": {"Stands": {"u:ana": "write"}}}
        vault["index"]["projects"] = {"Stands": {"description": ""}, "Customers": {"description": ""}}
        self.V._write_index(vault, self.V.now_iso())
        for name in ("100-FRAME-SUR", "101-PLATE"):
            self.V.change_project(self.V.open_vault(self.vault_dir), "vytas", name, "Stands")

    def as_user(self, name):
        self.me = {"user": name, "machine": "PC-" + name}

    def change_copy(self, file_name, text, days=1):
        """What a person does to a file of the working folder outside the vault: other content, saved `days` from now."""
        path = os.path.join(self.work, file_name)
        os.chmod(path, 0o666)
        write(path, text)
        when = __import__("time").time() + days * 86400
        os.utime(path, (when, when))
        return path

    def do(self, action, **data):
        return self.m.pdm_dispatch(action, data)

    def item(self, res, name):
        return [i for i in res["items"] if i["name"] == name][0]

    def record(self, name):
        return self.V.read_item(self.V.open_vault(self.vault_dir), name)


class Listing(Base):
    def test_no_vault_folder_set_says_where_to_set_it(self):
        self.settings["PDM_VAULT"] = ""
        res = self.do("list")
        self.assertEqual([res["ok"], res.get("needSettings")], [False, True])
        self.assertIn("Vault folder", res["error"])

    def test_a_folder_without_a_vault_is_told_plainly(self):
        self.settings["PDM_VAULT"] = os.path.join(self.dir, "nothing-here")
        res = self.do("list")
        self.assertEqual([res["ok"], res.get("needSettings")], [False, True])
        self.assertIn("no vault in", res["error"])

    def test_the_list_carries_everything_the_window_shows(self):
        res = self.do("list")
        self.assertTrue(res["ok"])
        self.assertEqual([res["vaultName"], res["vault"], res["workDir"], res["user"], res["roots"]],
                         ["Shop vault", self.vault_dir, self.work, "ana", ["100-frame-sur"]])
        asm = self.item(res, "100-FRAME-SUR")
        self.assertEqual([asm["kind"], asm["number"], asm["rev"], asm["files"], asm["owner"], asm["work"]], ["assembly", "100", 1, ["step", "pdf"], "", "none"])
        self.assertEqual([(c["name"], c["qty"]) for c in asm["children"]], [("101-PLATE", 2), ("Washer M4", 4)])
        self.assertIsNone(res["active"])

    def test_the_working_folder_has_a_default(self):
        self.settings["PDM_WORKDIR"] = ""
        # Documents\RouteFab Vault; on a PC where only the folder of a version before 1.17 is there, that one
        docs = os.path.join(os.path.expanduser("~"), "Documents")
        new, old = os.path.join(docs, "RouteFab Vault"), os.path.join(docs, "LaserCAM Vault")
        expected = old if not os.path.isdir(new) and os.path.isdir(old) else new
        self.assertEqual(self.do("list")["workDir"], expected)


class Opening(Base):
    def test_open_copies_the_model_to_the_working_folder_and_opens_the_copy(self):
        res = self.do("open", name="100-FRAME-SUR")
        self.assertTrue(res["ok"], res.get("error"))
        self.assertEqual(self.imported, [("100-FRAME-SUR.step", "step", "STEP-ASM")])
        copy = os.path.join(self.work, "100-FRAME-SUR.step")
        self.assertFalse(os.stat(copy).st_mode & stat.S_IWRITE)             # not the owner: a read-only copy
        self.assertIn("Opened A-01.", res["message"])
        self.assertIn("Read-only", res["message"])
        self.assertEqual(self.item(res, "100-FRAME-SUR")["work"], "current")
        # the document remembers which item of the vault it is
        self.assertEqual(res["active"], {"name": "100-FRAME-SUR", "inVault": True, "rev": 1, "openedRev": 1, "owner": "", "mine": False,
                                         "label": "A-01", "nextLabel": "A-02", "nextMajor": "B-01", "project": ""})

    def test_the_owner_is_told_the_copy_is_theirs(self):
        self.do("take", name="100-FRAME-SUR")
        res = self.do("open", name="100-FRAME-SUR")
        self.assertIn("Yours", res["message"])
        self.assertTrue(os.stat(os.path.join(self.work, "100-FRAME-SUR.step")).st_mode & stat.S_IWRITE)

    def test_a_fusion_archive_is_opened_rather_than_the_step_when_the_vault_has_one(self):
        self.do("take", name="101-PLATE")
        self.design = design_of(Comp("101-PLATE v2"))
        self.assertTrue(self.do("checkin", note="from fusion")["ok"])
        self.imported = []
        self.do("open", name="101-PLATE")
        self.assertEqual([(n, k) for n, k, _ in self.imported], [("101-PLATE.f3d", "f3d")])

    def test_an_item_without_a_model_cannot_be_opened(self):
        res = self.do("open", name="Washer M4")
        self.assertFalse(res["ok"])
        self.assertIn("no model", res["error"])
        self.assertEqual(self.imported, [])

    def test_a_drawing_or_flat_pattern_opens_as_a_copy_in_the_program_windows_uses_for_it(self):
        res = self.do("openFile", name="101-PLATE", kind="dxf")
        self.assertTrue(res["ok"])
        self.assertEqual(self.started, [os.path.join(self.work, "101-PLATE.dxf")])
        self.assertEqual(read(self.started[0]), "DXF-1")


    def test_a_file_windows_has_no_program_for_is_shown_in_its_folder(self):
        def no_program(path):
            raise OSError(-2147221003, "Application not found")
        self.m.pdm_start_file = no_program
        shown = []
        self.m.pdm_show_in_folder = lambda path: shown.append(path)
        res = self.do("openFile", name="101-PLATE", kind="step")
        self.assertTrue(res["ok"], res.get("error"))
        self.assertEqual([os.path.basename(x) for x in shown], ["101-PLATE.step"])
        self.assertIn("no program", res["message"])


class Owning(Base):
    def test_take_and_release(self):
        res = self.do("take", name="101-PLATE")
        self.assertEqual([self.item(res, "101-PLATE")["owner"], self.item(res, "101-PLATE")["mine"]], ["ana", True])
        self.assertIn("Yours now", res["message"])
        res = self.do("release", name="101-PLATE")
        self.assertEqual(self.item(res, "101-PLATE")["owner"], "")

    def test_someone_elses_item_is_refused_with_their_name(self):
        self.do("take", name="101-PLATE")
        self.me = {"user": "ben", "machine": "PC-2"}
        res = self.do("take", name="101-PLATE")
        self.assertFalse(res["ok"])
        self.assertIn("owned by ana", res["error"])
        self.assertEqual(self.item(res, "101-PLATE")["owner"], "ana")      # the list still comes, so the window is up to date

    def test_take_with_everything_inside_says_what_it_could_not_take(self):
        self.me = {"user": "ben", "machine": "PC-2"}
        self.do("take", name="Washer M4")
        self.me = {"user": "ana", "machine": "PC-1"}
        res = self.do("take", name="100-FRAME-SUR", deep=True)
        self.assertTrue(res["ok"])
        self.assertEqual([self.item(res, n)["owner"] for n in ("100-FRAME-SUR", "101-PLATE", "Washer M4")], ["ana", "ana", "ben"])
        self.assertIn("Washer M4", res["message"])
        self.assertIn("ben", res["message"])


class CheckingIn(Base):
    def test_without_ownership_it_is_refused(self):
        self.do("open", name="100-FRAME-SUR")
        res = self.do("checkin", note="x")
        self.assertFalse(res["ok"])
        self.assertRegex(res["error"], "(?i)take ownership")
        self.assertEqual(self.exports, [])                                  # nothing is exported for a check-in that cannot happen

    def test_the_owners_check_in_adds_a_revision_with_the_model_from_fusion(self):
        self.do("take", name="100-FRAME-SUR")
        self.do("open", name="100-FRAME-SUR")
        res = self.do("checkin", note="moved a hole")
        self.assertTrue(res["ok"], res.get("error"))
        self.assertEqual(self.exports, ["100-FRAME-SUR"])                    # the product, not the "Untitled" document around it
        rec = self.record("100-FRAME-SUR")
        self.assertEqual([rec["rev"], rec["files"]["step"]["rev"], rec["files"]["f3d"]["rev"], rec["files"]["pdf"]["rev"]], [2, 2, 2, 1])
        self.assertEqual([rec["history"][-1]["by"], rec["history"][-1]["note"]], ["ana", "moved a hole"])
        self.assertEqual(read(self.V.file_path(self.V.open_vault(self.vault_dir), rec, "step")), "STEP of 100-FRAME-SUR #1")
        self.assertEqual(rec["item"]["number"], "100")                       # the data the vault had stays
        # the structure is the one of the Fusion model; the library washer is known by the end of its name
        self.assertEqual([(c["name"], c["qty"]) for c in rec["children"]], [("101-PLATE", 2), ("Washer M4", 4)])
        self.assertIn("Checked in: A-02", res["message"])
        self.assertEqual([self.item(res, "100-FRAME-SUR")["owner"], res["active"]["openedRev"]], ["", 2])

    def test_keep_ownership(self):
        self.do("take", name="100-FRAME-SUR")
        self.do("open", name="100-FRAME-SUR")
        res = self.do("checkin", note="first step", keep=True)
        self.assertEqual(self.item(res, "100-FRAME-SUR")["owner"], "ana")

    def test_a_changed_structure_goes_into_the_vault(self):
        self.do("take", name="100-FRAME-SUR")
        self.do("open", name="100-FRAME-SUR")
        inner = self.design.rootComponent.occurrences[0].component
        inner.occurrences.append(Occ(Comp("102-NEW-BRACKET")))
        res = self.do("checkin", note="bracket added")
        rec = self.record("100-FRAME-SUR")
        self.assertEqual([(c["name"], c["qty"]) for c in rec["children"]], [("101-PLATE", 2), ("Washer M4", 4), ("102-NEW-BRACKET", 1)])
        self.assertEqual(rec["history"][-1]["changed"], ["item", "step", "f3d"])
        new = self.record("102-NEW-BRACKET")                                  # a part the vault did not know is added to it
        self.assertEqual([new["rev"], new["item"]["kind"], new["item"]["number"]], [1, "other", "102"])
        self.assertIn("102-NEW-BRACKET", res["message"])

    def test_a_new_design_is_checked_in_as_a_new_item(self):
        self.design = design_of(Comp("300-BOX v4", [Comp("301-LID"), Comp("101-PLATE")]))
        res = self.do("checkin", note="new product")
        self.assertTrue(res["ok"], res.get("error"))
        rec = self.record("300-BOX")
        self.assertEqual([rec["rev"], rec["item"]["kind"], sorted(rec["files"])], [1, "assembly", ["f3d", "step"]])
        self.assertEqual([(c["name"], c["qty"]) for c in rec["children"]], [("301-LID", 1), ("101-PLATE", 1)])
        self.assertEqual(self.record("301-LID")["rev"], 1)
        self.assertEqual(self.record("101-PLATE")["rev"], 1)                  # a part the vault has is not touched
        self.assertEqual(res["active"]["name"], "300-BOX")

    def test_an_unnamed_design_is_not_checked_in(self):
        self.design = design_of(Comp("Untitled"))
        res = self.do("checkin", note="x")
        self.assertFalse(res["ok"])
        self.assertIn("name", res["error"])

    def test_no_open_design(self):
        res = self.do("checkin", note="x")
        self.assertFalse(res["ok"])
        self.assertIn("No design is open", res["error"])

    def test_when_fusion_cannot_export_the_model_nothing_is_checked_in(self):
        self.do("take", name="100-FRAME-SUR")
        self.do("open", name="100-FRAME-SUR")
        self.m.pdm_export_model = lambda design, root, step_path, f3d_path: {}
        res = self.do("checkin", note="x")
        self.assertFalse(res["ok"])
        self.assertIn("could not export", res["error"])
        self.assertEqual(self.record("100-FRAME-SUR")["rev"], 1)


class ProjectsAndAccess(Base):
    def test_the_list_carries_projects_labels_and_what_the_person_may_do(self):
        self.staff()
        res = self.do("list")
        self.assertEqual([res["projects"], res["admin"]], [["Customers", "Stands"], False])
        plate, washer = self.item(res, "101-PLATE"), self.item(res, "Washer M4")
        self.assertEqual([plate["project"], plate["label"], plate["access"]], ["Stands", "A-01", "write"])
        self.assertEqual([washer["project"], washer["access"]], ["", "read"])
        self.assertEqual([res["writeIn"], res["manageIn"]], [["Stands"], []])       # where a document may be put, where a project may be made
        self.as_user("vytas")
        res = self.do("list")
        self.assertEqual([res["admin"], res["writeIn"], res["manageIn"]], [True, ["", "Customers", "Stands"], ["", "Customers", "Stands"]])

    def test_a_document_the_person_may_not_read_is_not_shown(self):
        self.staff()
        self.as_user("guest")                        # not a user of the vault
        res = self.do("list")
        self.assertEqual([res["items"], res["projects"]], [[], []])
        self.assertFalse(self.do("open", name="101-PLATE")["ok"])
        self.assertEqual(self.imported, [])

    def test_without_write_nothing_can_be_taken(self):
        self.staff()
        res = self.do("take", name="Washer M4")      # in no project: ana only reads there
        self.assertFalse(res["ok"])
        self.assertIn("may not take ownership", res["error"])
        self.assertIn("reads by default", res["error"])
        self.assertTrue(self.do("take", name="101-PLATE")["ok"])

    def test_take_with_everything_inside_says_what_the_person_may_not_change(self):
        self.staff()
        res = self.do("take", name="100-FRAME-SUR", deep=True)
        self.assertEqual([self.item(res, n)["owner"] for n in ("100-FRAME-SUR", "101-PLATE", "Washer M4")], ["ana", "ana", ""])
        self.assertIn("No write access: Washer M4", res["message"])

    def test_releasing_a_colleagues_ownership_takes_an_administrator(self):
        self.staff()
        self.do("take", name="101-PLATE")
        self.as_user("ben")
        res = self.do("release", name="101-PLATE", force=True)
        self.assertIn("only an administrator", res["error"])
        self.as_user("vytas")
        res = self.do("release", name="101-PLATE", force=True)
        self.assertTrue(res["ok"], res.get("error"))
        self.assertEqual(self.item(res, "101-PLATE")["owner"], "")

    def test_a_document_is_moved_to_another_project(self):
        self.staff()
        res = self.do("changeProject", name="101-PLATE", project="Customers")
        self.assertIn("may not put documents into", res["error"])         # ana writes in Stands only
        self.as_user("vytas")
        res = self.do("changeProject", name="101-PLATE", project="Customers")
        self.assertEqual(self.item(res, "101-PLATE")["project"], "Customers")
        self.assertIn("Customers", res["message"])
        res = self.do("changeProject", name="101-PLATE", project="")
        self.assertEqual(self.item(res, "101-PLATE")["project"], "")

    def test_projects_are_made_renamed_and_deleted_from_the_window(self):
        self.staff()
        self.assertIn("may not make or change projects", self.do("projectAdd", path="Stands/Holders")["error"])
        self.as_user("vytas")
        res = self.do("projectAdd", path="Stands/Holders")
        self.assertEqual(res["projects"], ["Customers", "Stands", "Stands/Holders"])
        res = self.do("projectRename", path="Stands", to="Monitor stands")
        self.assertEqual(res["projects"], ["Customers", "Monitor stands", "Monitor stands/Holders"])
        self.assertEqual(self.item(res, "101-PLATE")["project"], "Monitor stands")
        self.assertIn("has projects inside", self.do("projectDelete", path="Monitor stands")["error"])
        res = self.do("projectDelete", path="Monitor stands/Holders")
        self.assertEqual(res["projects"], ["Customers", "Monitor stands"])

    def test_explain_access_says_what_the_person_may_do_and_why(self):
        self.staff()
        self.assertEqual(self.do("access", name="101-PLATE")["message"], 'You may open and change it: set for ana on the project "Stands".')
        self.assertRegex(self.do("access", name="Washer M4")["message"], "You may only open it: .*reads by default")
        self.assertRegex(self.do("access", project="Customers")["message"], "You may only open the documents here: ")

    def test_deleting_is_for_an_administrator_and_destroys_nothing(self):
        self.staff()
        self.assertIn("only an administrator", self.do("delete", name="100-FRAME-SUR")["error"])
        self.as_user("vytas")
        self.assertIn("is used in 100-FRAME-SUR", self.do("delete", name="101-PLATE")["error"])
        res = self.do("delete", name="100-FRAME-SUR")
        self.assertTrue(res["ok"], res.get("error"))
        self.assertEqual([i["name"] for i in res["items"] if i["name"] == "100-FRAME-SUR"], [])
        kept = os.listdir(os.path.join(self.vault_dir, "deleted"))
        self.assertEqual(len(kept), 1)
        self.assertTrue(os.path.isfile(os.path.join(self.vault_dir, "deleted", kept[0], "r001", "100-FRAME-SUR.step")))


class InformationAndNotes(Base):
    def test_document_information_has_what_the_solidworks_window_shows(self):
        self.staff()
        self.do("take", name="101-PLATE")
        self.do("open", name="101-PLATE")
        self.do("checkin", note="hole moved", keep=True)
        self.do("note", name="101-PLATE", text="ask the customer about the radius")
        info = self.do("info", name="101-PLATE")["info"]
        self.assertEqual([info["name"], info["number"], info["project"], info["label"], info["owner"]], ["101-PLATE", "101", "Stands", "A-02", "ana"])
        self.assertEqual(info["whereUsed"], ["100-FRAME-SUR"])
        self.assertEqual([(h["label"], h["by"], h["note"], h["savedIn"]) for h in info["history"]],
                         [("A-02", "ana", "hole moved", "Fusion 2.0.19"), ("A-01", "importer", "first", "")])
        self.assertEqual([(n["by"], n["text"]) for n in info["notes"]], [("ana", "ask the customer about the radius")])
        self.assertEqual(info["madeWith"], "Fusion 2.0.19")
        self.assertEqual(sorted(f["kind"] for f in info["files"]), ["dxf", "f3d", "step"])
        self.assertEqual(info["access"]["level"], "write")

    def test_a_note_makes_no_revision_and_an_empty_one_is_refused(self):
        res = self.do("note", name="101-PLATE", text="  check the bend  ")
        self.assertTrue(res["ok"], res.get("error"))
        rec = self.record("101-PLATE")
        self.assertEqual([rec["rev"], [n["text"] for n in rec["notes"]]], [1, ["check the bend"]])
        self.assertEqual(self.item(res, "101-PLATE")["notes"][0][-14:], "check the bend")
        self.assertIn("note is empty", self.do("note", name="101-PLATE", text=" ")["error"])


class Asking(Base):
    def test_open_asks_before_a_newer_file_of_the_working_folder_is_touched(self):
        self.do("open", name="101-PLATE")
        self.change_copy("101-PLATE.step", "changed outside the vault")
        res = self.do("open", name="101-PLATE")
        self.assertTrue(res["ok"])
        self.assertEqual([res["ask"]["kind"], res["ask"]["action"], [(f["file"], f["mine"], f["known"]) for f in res["ask"]["files"]]],
                         ["newer", "open", [("101-PLATE.step", False, True)]])
        self.assertEqual(len(self.imported), 1)      # nothing was opened or replaced while the question is open
        res = self.do("open", name="101-PLATE", asked=True, keep=["101-PLATE.step"])
        self.assertEqual(self.imported[-1][2], "changed outside the vault")
        self.assertIn("newer than the vault's", res["message"])
        res = self.do("open", name="101-PLATE", asked=True, replace=["101-PLATE.step"])
        self.assertEqual(self.imported[-1][2], "STEP-P")
        self.assertNotIn("ask", self.do("open", name="101-PLATE"))        # the vault's own copy is nothing to ask about

    def test_open_and_take_ownership_is_one_step_and_asks_first(self):
        res = self.do("open", name="101-PLATE", take=True)
        self.assertEqual([self.item(res, "101-PLATE")["owner"], len(self.imported)], ["ana", 1])
        self.assertIn("Yours", res["message"])
        self.do("release", name="101-PLATE")
        self.change_copy("101-PLATE.step", "changed outside the vault")
        res = self.do("open", name="101-PLATE", take=True)
        self.assertIn("ask", res)
        self.assertEqual(self.item(res, "101-PLATE")["owner"], "")       # a question that is not answered takes nothing

    def test_check_in_asks_about_a_newer_flat_pattern_and_takes_it_only_when_told(self):
        self.do("open", name="101-PLATE", take=True)
        self.do("openFile", name="101-PLATE", kind="dxf")
        self.change_copy("101-PLATE.dxf", "DXF made by hand")
        res = self.do("checkin", note="x", keep=True)
        self.assertEqual([res["ask"]["kind"], res["ask"]["action"], [f["file"] for f in res["ask"]["files"]]], ["take", "checkin", ["101-PLATE.dxf"]])
        self.assertEqual([self.record("101-PLATE")["rev"], self.exports], [1, []])     # nothing is exported or checked in yet
        res = self.do("checkin", note="x", keep=True, asked=True)
        rec = self.record("101-PLATE")
        self.assertEqual([rec["rev"], rec["files"]["dxf"]["rev"]], [2, 1])
        self.assertIn("newer than the vault's: 101-PLATE.dxf", res["message"])
        res = self.do("checkin", note="with the flat pattern", asked=True, take=["101-PLATE.dxf"])
        rec = self.record("101-PLATE")
        self.assertEqual([rec["rev"], rec["files"]["dxf"]["rev"]], [3, 3])


class CheckInLikeSolidWorks(Base):
    def test_the_next_letter(self):
        self.do("open", name="100-FRAME-SUR", take=True)
        res = self.do("list")
        self.assertEqual([res["active"]["label"], res["active"]["nextLabel"], res["active"]["nextMajor"]], ["A-01", "A-02", "B-01"])
        res = self.do("checkin", note="released", major=True)
        self.assertIn("B-01", res["message"])
        self.assertEqual(self.item(res, "100-FRAME-SUR")["label"], "B-01")

    def test_the_fusion_release_is_written_with_the_revision(self):
        self.do("open", name="100-FRAME-SUR", take=True)
        self.do("checkin", note="x")
        rec = self.record("100-FRAME-SUR")
        self.assertEqual([rec["history"][-1]["cadVersion"], rec["source"]["cad"], rec["source"]["cadVersion"]], ["2.0.19", "fusion", "2.0.19"])
        self.assertNotIn("cadVersion", rec["history"][0])

    def test_a_check_in_saves_the_document_in_fusion_too(self):
        self.do("open", name="100-FRAME-SUR", take=True)
        res = self.do("checkin", note="moved a hole")
        self.assertEqual(self.cloud, [("100-FRAME-SUR", "RouteFab vault A-01"), ("100-FRAME-SUR", "RouteFab vault A-02: moved a hole")])   # at Open, at Check in
        self.assertIn("Saved in Fusion too.", res["message"])

    def test_when_fusion_cannot_save_its_own_copy_the_vault_still_has_the_revision_and_the_person_is_told(self):
        self.m.pdm_cloud_save = lambda design, name, text: "Fusion did not save its own copy: save it yourself."
        self.do("open", name="100-FRAME-SUR", take=True)
        res = self.do("checkin", note="x")
        self.assertTrue(res["ok"])
        self.assertEqual(self.record("100-FRAME-SUR")["rev"], 2)
        self.assertIn("did not save its own copy", res["message"])

    def test_nothing_changed_nothing_saved(self):
        self.do("open", name="100-FRAME-SUR", take=True)
        self.do("checkin", note="x", keep=True)
        self.m.pdm_export_model = lambda design, root, step_path, f3d_path: {"step": step_path, "f3d": f3d_path}   # the same files again
        self.cloud[:] = []
        res = self.do("checkin", note="again")
        self.assertIn("Nothing changed", res["message"])
        self.assertEqual(self.cloud, [])

    def test_a_new_design_goes_into_the_project_picked_and_is_refused_where_the_person_may_not_write(self):
        self.staff()
        self.design = design_of(Comp("300-BOX", [Comp("301-LID")]))
        res = self.do("checkin", note="new", project="Customers")
        self.assertFalse(res["ok"])
        self.assertIn("may not add documents", res["error"])
        self.assertIsNone(self.record("300-BOX"))
        res = self.do("checkin", note="new", project="Stands")
        self.assertTrue(res["ok"], res.get("error"))
        self.assertEqual([self.record("300-BOX")["project"], self.record("301-LID")["project"]], ["Stands", "Stands"])


class FusionDocuments(Base):
    """A document opened from the vault is saved in Fusion at once, under its name, and is found again there."""

    def fusion(self):
        """A stand-in for Fusion's own storage: every save makes a document or its next version."""
        self.docs = {}                               # id -> latest version number
        self.reopened = []

        def save(design, name, text):
            doc_id = getattr(design, "cloud_id", None)
            if doc_id is None:
                doc_id = design.cloud_id = "urn:doc:%d" % (len(self.docs) + 1)
                self.docs[doc_id] = 0
            self.docs[doc_id] += 1
            self.cloud.append((name, text))
            return "Saved in Fusion too."
        self.m.pdm_cloud_save = save
        self.m.pdm_cloud_id = lambda design: {"id": design.cloud_id, "version": self.docs[design.cloud_id]} if getattr(design, "cloud_id", None) else None
        self.m.pdm_cloud_find = lambda doc_id: {"version": self.docs[doc_id]} if doc_id in self.docs else None

        def reopen(doc_id):
            self.reopened.append(doc_id)
            return self.design
        self.m.pdm_cloud_open = reopen

    def test_open_saves_the_document_in_fusion_under_the_name_of_the_item(self):
        res = self.do("open", name="101-PLATE")
        self.assertEqual(self.cloud, [("101-PLATE", "RouteFab vault A-01")])
        self.assertIn("Saved in Fusion too.", res["message"])

    def test_the_same_revision_opened_again_is_the_same_fusion_document(self):
        self.fusion()
        self.do("open", name="101-PLATE")
        res = self.do("open", name="101-PLATE")
        self.assertEqual([len(self.imported), self.reopened, len(self.cloud)], [1, ["urn:doc:1"], 1])     # not imported, not saved again
        self.assertIn("Already in Fusion", res["message"])

    def test_a_newer_revision_of_the_vault_is_opened_from_the_vault(self):
        self.fusion()
        self.do("open", name="101-PLATE")
        self.V.checkin(self.V.open_vault(self.vault_dir), [{"name": "101-PLATE", "item": {"kind": "sheet", "name": "101-PLATE"},
                                                             "files": {"step": write(os.path.join(self.dir, "p2.step"), "STEP-P2")}}], by="ben")
        self.do("open", name="101-PLATE")
        self.assertEqual([[i[2] for i in self.imported], self.reopened], [["STEP-P", "STEP-P2"], []])
        self.assertEqual(self.cloud[-1], ("101-PLATE", "RouteFab vault A-02"))

    def test_a_fusion_document_saved_again_without_ownership_is_told_and_a_fresh_copy_brings_the_vaults_file(self):
        self.fusion()
        self.do("open", name="101-PLATE")
        self.docs["urn:doc:1"] = 2                   # the person pressed Save in Fusion on a read-only copy
        res = self.do("open", name="101-PLATE")
        self.assertEqual([len(self.imported), self.reopened], [1, ["urn:doc:1"]])
        self.assertIn("may differ from the vault's file", res["message"])
        res = self.do("open", name="101-PLATE", fresh=True)
        self.assertEqual([len(self.imported), self.imported[-1][2], sorted(self.docs)], [2, "STEP-P", ["urn:doc:1", "urn:doc:2"]])
        self.assertNotIn("may differ", self.do("open", name="101-PLATE")["message"])   # the fresh one is the document from now on
        self.assertEqual(self.reopened[-1], "urn:doc:2")

    def test_the_owners_fusion_document_is_their_unfinished_work(self):
        self.fusion()
        self.do("open", name="101-PLATE", take=True)
        self.docs["urn:doc:1"] = 4                   # saved in Fusion a few times while working
        self.do("open", name="101-PLATE")
        self.assertEqual([len(self.imported), self.reopened], [1, ["urn:doc:1"]])

    def test_after_a_check_in_the_fusion_document_is_the_new_revision(self):
        self.fusion()
        self.do("open", name="100-FRAME-SUR", take=True)
        self.do("checkin", note="x")
        self.assertEqual(self.docs, {"urn:doc:1": 2})                  # the same document, its next version
        self.do("open", name="100-FRAME-SUR")
        self.assertEqual([len(self.imported), self.reopened], [1, ["urn:doc:1"]])

    def test_a_fusion_document_that_is_gone_is_made_again_from_the_vault(self):
        self.fusion()
        self.do("open", name="101-PLATE")
        self.docs.clear()                            # deleted in Fusion
        self.do("open", name="101-PLATE")
        self.assertEqual([len(self.imported), self.reopened], [2, []])


class Raises(object):
    """A property of Fusion that fails when it is read."""
    def __init__(self, **props):
        self.__dict__["_props"] = props

    def __getattr__(self, name):
        if name in self._props:
            return self._props[name]
        raise RuntimeError("2 : InternalValidationError : id.size()")


class InsideFusion(Base):
    def folders(self):
        made = []

        def add(name):
            made.append(name)
            return types.SimpleNamespace(name=name)
        return types.SimpleNamespace(itemByName=lambda name: None, add=add), made

    def unsaved(self, saved):
        return types.SimpleNamespace(isSaved=False, saveAs=lambda name, folder, text, tag: (saved.append((name, folder.name, text)), True)[1])

    def test_the_panel_is_docked_at_the_side_whenever_it_is_shown(self):
        core = sys.modules["adsk.core"]
        core.PaletteDockingStates = types.SimpleNamespace(PaletteDockStateFloating=0, PaletteDockStateRight=4)
        core.PaletteDockingOptions = types.SimpleNamespace(PaletteDockOptionsToVerticalOnly=1)
        pal = types.SimpleNamespace(isVisible=False, dockingState=0, dockingOption=None)     # it was left floating
        self.m._ui = types.SimpleNamespace(palettes=types.SimpleNamespace(itemById=lambda i: pal))
        self.m.show_vault_palette()
        self.assertEqual([pal.isVisible, pal.dockingState, pal.dockingOption], [True, 4, 1])

    def test_with_no_active_project_the_document_is_saved_where_the_person_works(self):
        folders, made = self.folders()
        project = types.SimpleNamespace(name="Stands", rootFolder=types.SimpleNamespace(dataFolders=folders))
        never_saved = Raises()                                             # asking it for its file fails
        other = types.SimpleNamespace(dataFile=types.SimpleNamespace(parentProject=project))
        self.m._app = types.SimpleNamespace(data=Raises(), documents=Coll([never_saved, other]))
        saved = []
        said = self.real_cloud_save(types.SimpleNamespace(parentDocument=self.unsaved(saved)), "101-PLATE", "RouteFab vault A-01")
        self.assertEqual([saved, made], [[("101-PLATE", "RouteFab Vault", "RouteFab vault A-01")], ["RouteFab Vault"]])
        self.assertEqual(said, "Saved in Fusion: Stands / RouteFab Vault.")

    def test_the_active_project_is_used_when_fusion_names_one(self):
        folders, made = self.folders()
        project = types.SimpleNamespace(name="Customers", rootFolder=types.SimpleNamespace(dataFolders=folders))
        self.m._app = types.SimpleNamespace(data=types.SimpleNamespace(activeProject=project), documents=Coll())
        saved = []
        said = self.real_cloud_save(types.SimpleNamespace(parentDocument=self.unsaved(saved)), "101-PLATE", "x")
        self.assertEqual(len(saved), 1)
        self.assertEqual(said, "Saved in Fusion: Customers / RouteFab Vault.")

    def test_with_no_project_to_save_in_the_person_is_told_what_to_do(self):
        self.m._app = types.SimpleNamespace(data=Raises(), documents=Coll())
        saved = []
        said = self.real_cloud_save(types.SimpleNamespace(parentDocument=self.unsaved(saved)), "101-PLATE", "x")
        self.assertEqual(saved, [])
        self.assertIn("Pick one in the data panel", said)


class ShortTexts(Base):
    """The window says little: the name of the document is in the tree already, the details are in Document information."""

    def test_what_the_window_says_is_short_and_never_repeats_the_name_of_the_document(self):
        self.staff()
        said = [
            self.do("open", name="101-PLATE", take=True),
            self.do("note", name="101-PLATE", text="check the bend"),
            self.do("checkin", note="hole moved", keep=True),
            self.do("release", name="101-PLATE"),
            self.do("take", name="101-PLATE"),
            self.do("access", name="101-PLATE"),
            self.do("open", name="101-PLATE"),
        ]
        self.as_user("vytas")
        said.append(self.do("release", name="101-PLATE", force=True))
        said.append(self.do("changeProject", name="101-PLATE", project="Customers"))
        for res in said:
            self.assertTrue(res["ok"], res.get("error"))
            self.assertNotIn("101-PLATE", res["message"])
            self.assertLessEqual(len(res["message"]), 110, res["message"])


class Robustness(Base):
    def test_an_unknown_action_is_an_error_not_a_crash(self):
        res = self.do("explode")
        self.assertEqual(res["ok"], False)

    def test_an_unexpected_failure_is_logged_and_told_briefly(self):
        def boom(path, kind):
            raise RuntimeError("fusion said no")
        self.m.pdm_import_document = boom
        res = self.do("open", name="100-FRAME-SUR")
        self.assertFalse(res["ok"])
        self.assertIn("fusion said no", res["error"])
        self.assertIn("fusion said no", read(self.m.LOG_PATH))

    def test_the_message_from_the_page_is_answered_as_json(self):
        args = types.SimpleNamespace(action="list", data="{}", returnData="")
        self.m.VaultHtmlHandler().notify(args)
        self.assertTrue(json.loads(args.returnData)["ok"])

    def test_fusions_own_response_event_is_ignored(self):
        args = types.SimpleNamespace(action="response", data="whatever", returnData="")
        self.m.VaultHtmlHandler().notify(args)
        self.assertEqual(args.returnData, "")


if __name__ == "__main__":
    unittest.main()
