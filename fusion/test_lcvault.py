# -*- coding: utf-8 -*-
"""Tests of the vault rules as the Fusion add-in implements them (fusion/RouteFab/lcvault.py).

The same rules are tested for the Node tool in pdm/test/work.test.mjs; pdm/test/cross.test.mjs checks that the two
read each other's files.

    python fusion/test_lcvault.py
"""
import json
import os
import stat
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "RouteFab"))
import lcvault as V  # noqa: E402

ANA = {"user": "ana", "machine": "PC-1"}
BEN = {"user": "ben", "machine": "PC-2"}


def writable(path):
    return bool(os.stat(path).st_mode & stat.S_IWRITE)


def read(path):
    with open(path, "r", encoding="utf-8") as f:
        return f.read()


def write(path, text):
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)
    return path


class Base(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="lcvault-")
        self.vault = V.open_vault(os.path.join(self.dir, "vault"), create=True, name="Test vault")
        self.work = os.path.join(self.dir, "work")
        f = lambda name, text: write(os.path.join(self.dir, name), text)
        V.checkin(self.vault, [
            {"name": "100-FRAME-SUR", "item": {"kind": "assembly", "name": "100-FRAME-SUR", "number": "100"},
             "children": [{"name": "101-PLATE", "qty": 2}], "files": {"step": f("asm.step", "STEP-ASM")}},
            {"name": "101-PLATE", "item": {"kind": "sheet", "name": "101-PLATE", "number": "101", "material": "DC01", "sheet": {"thicknessMm": 2}},
             "files": {"step": f("p.step", "STEP-P"), "dxf": f("p.dxf", "DXF-1"), "cad": f("101-PLATE.SLDPRT", "SW-P")}},
        ], by="importer", at="2026-11-25T08:00:00Z", note="first")


class Names(unittest.TestCase):
    def test_one_key_for_every_spelling(self):
        for name in ("101-PLATE", "101-PLATE.SLDPRT", "101-PLATE v3", "101-PLATE:2", "101-PLATE (1)", "  101-PLATE   v12 "):
            self.assertEqual(V.key_of(name), "101-plate")
        self.assertEqual(V.key_of("09000-DIN2093-4.2x8x0.2"), "09000-din2093-4.2x8x0.2")

    def test_folder_name_windows_accepts(self):
        self.assertEqual(V.dir_of('a/b\\c:d*e?f"g<h>i|j'), "a_b_c_d_e_f_g_h_i_j")
        self.assertEqual(V.dir_of("name. "), "name")


class Vault(Base):
    def test_a_missing_vault_is_an_error(self):
        with self.assertRaises(V.VaultError):
            V.open_vault(os.path.join(self.dir, "none"))

    def test_checkin_stores_data_files_and_history(self):
        rec = V.read_item(self.vault, "101-plate.sldprt")
        self.assertEqual([rec["rev"], rec["number"], rec["item"]["material"]], [1, "101", "DC01"])
        self.assertEqual(sorted(rec["files"]), ["cad", "dxf", "step"])
        self.assertEqual(rec["history"], [{"rev": 1, "at": "2026-11-25T08:00:00Z", "by": "importer", "note": "first", "changed": ["item", "step", "dxf", "cad"]}])
        path = V.file_path(self.vault, rec, "cad")
        self.assertTrue(path.endswith(os.path.join("items", "101-PLATE", "r001", "101-PLATE.SLDPRT")))
        self.assertEqual(read(path), "SW-P")
        self.assertFalse(writable(path))                # the vault's own files are read-only
        self.assertEqual(V.read_item(self.vault, "100-FRAME-SUR")["children"], [{"key": "101-plate", "name": "101-PLATE", "qty": 2}])
        self.assertEqual(V.roots_of(self.vault), ["100-frame-sur"])

    def test_the_same_data_and_files_again_make_no_revision(self):
        rec = V.read_item(self.vault, "101-PLATE")
        r = V.checkin(self.vault, [{"name": "101-PLATE", "item": rec["item"], "files": {"cad": os.path.join(self.dir, "101-PLATE.SLDPRT")}}], by="x")
        self.assertEqual(r["unchanged"], ["101-PLATE"])
        self.assertEqual(V.read_item(self.vault, "101-PLATE")["rev"], 1)


class Ownership(Base):
    def test_one_owner_at_a_time(self):
        self.assertIsNone(V.owner_of(self.vault, "101-PLATE"))
        V.take_ownership(self.vault, "101-PLATE", ANA, at="2026-11-25T09:00:00Z")
        self.assertEqual(V.owner_of(self.vault, "101-PLATE"), {"user": "ana", "machine": "PC-1", "at": "2026-11-25T09:00:00Z"})
        self.assertEqual(V.open_vault(self.vault["dir"])["index"]["items"]["101-plate"]["owner"], "ana")
        with self.assertRaisesRegex(V.VaultError, "owned by ana"):
            V.take_ownership(self.vault, "101-PLATE", BEN)
        V.take_ownership(self.vault, "101-PLATE", ANA)
        with self.assertRaisesRegex(V.VaultError, "not in the vault"):
            V.take_ownership(self.vault, "NO-SUCH", ANA)

    def test_release(self):
        V.take_ownership(self.vault, "101-PLATE", ANA)
        with self.assertRaisesRegex(V.VaultError, "owned by ana"):
            V.release_ownership(self.vault, "101-PLATE", BEN)
        V.release_ownership(self.vault, "101-PLATE", BEN, force=True)
        self.assertIsNone(V.owner_of(self.vault, "101-PLATE"))
        self.assertNotIn("owner", V.open_vault(self.vault["dir"])["index"]["items"]["101-plate"])

    def test_an_import_leaves_another_owners_item_alone(self):
        V.take_ownership(self.vault, "101-PLATE", ANA)
        r = V.checkin(self.vault, [{"name": "101-PLATE", "item": {"kind": "sheet", "name": "101-PLATE"}}], by="ben")
        self.assertEqual(r["locked"], [{"name": "101-PLATE", "owner": "ana"}])
        self.assertEqual(V.read_item(self.vault, "101-PLATE")["rev"], 1)

    def test_a_stale_lock_does_not_block_for_ever(self):
        write(os.path.join(self.vault["dir"], "vault.lock"), json.dumps({"user": "ghost", "at": "2020-01-01T00:00:00Z"}))
        V.take_ownership(self.vault, "101-PLATE", ANA)
        self.assertFalse(os.path.exists(os.path.join(self.vault["dir"], "vault.lock")))


class WorkingFolder(Base):
    def test_checkout_is_read_only_for_someone_who_does_not_own_the_item(self):
        r = V.checkout(self.vault, "101-PLATE", self.work, BEN, kinds=["cad", "step"])
        self.assertEqual([(x["kind"], x["state"], x["writable"]) for x in r["files"]], [("cad", "copied", False), ("step", "copied", False)])
        cad = os.path.join(self.work, "101-PLATE.SLDPRT")
        self.assertEqual([r["files"][0]["path"], read(cad), writable(cad)], [cad, "SW-P", False])
        self.assertEqual(V.work_state(self.vault, "101-PLATE", self.work), {"step": "current", "dxf": "none", "pdf": "none", "cad": "current", "f3d": "none", "drw": "none"})

    def test_ownership_makes_the_copy_writable(self):
        V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad"])
        cad = os.path.join(self.work, "101-PLATE.SLDPRT")
        V.take_ownership(self.vault, "101-PLATE", ANA, work_dir=self.work)
        self.assertTrue(writable(cad))
        V.release_ownership(self.vault, "101-PLATE", ANA, work_dir=self.work)
        self.assertFalse(writable(cad))

    def test_the_owners_unfinished_work_is_kept(self):
        V.take_ownership(self.vault, "101-PLATE", ANA)
        V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad"])
        cad = write(os.path.join(self.work, "101-PLATE.SLDPRT"), "edited")
        self.assertEqual(V.work_state(self.vault, "101-PLATE", self.work)["cad"], "modified")
        self.assertEqual(V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad"])["files"][0]["state"], "kept")
        self.assertEqual(read(cad), "edited")

    def test_a_changed_copy_of_a_non_owner_stays_when_newer_and_is_overwritten_when_older_with_no_copy_made(self):
        V.checkout(self.vault, "101-PLATE", self.work, BEN, kinds=["cad"])
        V.take_ownership(self.vault, "101-PLATE", BEN, work_dir=self.work)
        cad = write(os.path.join(self.work, "101-PLATE.SLDPRT"), "local change")
        V.release_ownership(self.vault, "101-PLATE", BEN, force=True)
        # saved after the vault's file: a newer file is never overwritten without a word
        r = V.checkout(self.vault, "101-PLATE", self.work, BEN, kinds=["cad"], at="2026-11-25T10:11:12Z")
        self.assertEqual([r["files"][0]["state"], read(cad)], ["kept", "local change"])
        # saved before the vault's file: the vault's file takes its place, and no copy is kept under another name
        os.chmod(cad, 0o666)
        os.utime(cad, (946684800, 946684800))
        r = V.checkout(self.vault, "101-PLATE", self.work, BEN, kinds=["cad"], at="2026-11-25T10:11:13Z")
        self.assertEqual([r["files"][0]["state"], read(cad)], ["replaced", "SW-P"])
        self.assertEqual([n for n in os.listdir(self.work) if "101-PLATE" in n], ["101-PLATE.SLDPRT"])


class CheckIn(Base):
    def test_only_the_owner_and_the_old_revision_stays(self):
        V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad", "step"])
        with self.assertRaisesRegex(V.VaultError, "(?i)take ownership"):
            V.checkin_work(self.vault, "101-PLATE", self.work, ANA, note="x")
        V.take_ownership(self.vault, "101-PLATE", ANA, work_dir=self.work)
        write(os.path.join(self.work, "101-PLATE.SLDPRT"), "SW-P rev B")
        with self.assertRaisesRegex(V.VaultError, "owned by ana"):
            V.checkin_work(self.vault, "101-PLATE", self.work, BEN, note="x")
        r = V.checkin_work(self.vault, "101-PLATE", self.work, ANA, note="hole moved", at="2026-11-25T11:00:00Z")
        self.assertEqual([r["rev"], r["changed"]], [2, ["cad"]])
        rec = V.read_item(V.open_vault(self.vault["dir"]), "101-PLATE")
        self.assertEqual([rec["rev"], rec["files"]["cad"]["rev"], rec["files"]["step"]["rev"], rec["item"]["material"]], [2, 2, 1, "DC01"])
        self.assertEqual(rec["history"][-1], {"rev": 2, "at": "2026-11-25T11:00:00Z", "by": "ana", "note": "hole moved", "changed": ["cad"]})
        items = os.path.join(self.vault["dir"], "items", "101-PLATE")
        self.assertEqual([read(os.path.join(items, "r001", "101-PLATE.SLDPRT")), read(os.path.join(items, "r002", "101-PLATE.SLDPRT"))], ["SW-P", "SW-P rev B"])
        # ownership went back, the copy is read-only again and counts as current
        self.assertIsNone(V.owner_of(self.vault, "101-PLATE"))
        self.assertFalse(writable(os.path.join(self.work, "101-PLATE.SLDPRT")))
        self.assertEqual(V.work_state(self.vault, "101-PLATE", self.work)["cad"], "current")

    def test_keep_and_nothing_changed(self):
        V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad"])
        V.take_ownership(self.vault, "101-PLATE", ANA, work_dir=self.work)
        r = V.checkin_work(self.vault, "101-PLATE", self.work, ANA, note="nothing", keep=True)
        self.assertEqual([r.get("unchanged"), r["rev"]], [True, 1])
        self.assertEqual(V.owner_of(self.vault, "101-PLATE")["user"], "ana")

    def test_new_children_and_a_fresh_export_go_in_together(self):
        V.take_ownership(self.vault, "100-FRAME-SUR", ANA)
        step = write(os.path.join(self.dir, "export.step"), "STEP-ASM-2")
        f3d = write(os.path.join(self.dir, "export.f3d"), "F3D")
        r = V.checkin_work(self.vault, "100-FRAME-SUR", self.work, ANA, note="third plate",
                           children=[{"name": "101-PLATE", "qty": 3}], files={"step": step, "f3d": f3d})
        self.assertEqual(r["changed"], ["item", "step", "f3d"])
        rec = V.read_item(self.vault, "100-FRAME-SUR")
        self.assertEqual(rec["children"], [{"key": "101-plate", "name": "101-PLATE", "qty": 3}])
        self.assertEqual([rec["files"]["step"]["name"], rec["files"]["f3d"]["name"]], ["100-FRAME-SUR.step", "100-FRAME-SUR.f3d"])

    def test_a_copy_from_an_older_revision_is_refused(self):
        V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad"])
        other = write(os.path.join(self.dir, "new.SLDPRT"), "SW-P other")
        V.checkin(self.vault, [{"name": "101-PLATE", "item": V.read_item(self.vault, "101-PLATE")["item"], "files": {"cad": other}}], by="importer")
        self.assertEqual(V.work_state(self.vault, "101-PLATE", self.work)["cad"], "outdated")
        V.take_ownership(self.vault, "101-PLATE", ANA, work_dir=self.work)
        write(os.path.join(self.work, "101-PLATE.SLDPRT"), "mine")
        with self.assertRaisesRegex(V.VaultError, "older revision"):
            V.checkin_work(self.vault, "101-PLATE", self.work, ANA, note="x")


class Listing(Base):
    def test_what_the_vault_window_shows(self):
        V.take_ownership(self.vault, "101-PLATE", ANA)
        V.checkout(self.vault, "101-PLATE", self.work, ANA, kinds=["cad"])
        write(os.path.join(self.work, "101-PLATE.SLDPRT"), "edited")
        got = V.list_items(self.vault, self.work, BEN)
        plate = [i for i in got["items"] if i["name"] == "101-PLATE"][0]
        self.assertEqual(got["roots"], ["100-frame-sur"])
        self.assertEqual([plate["rev"], plate["owner"], plate["mine"], plate["work"], plate["files"]], [1, "ana", False, "modified", ["step", "dxf", "cad"]])
        asm = [i for i in got["items"] if i["name"] == "100-FRAME-SUR"][0]
        self.assertEqual([asm["children"], asm["owner"], asm["work"]], [[{"key": "101-plate", "name": "101-PLATE", "qty": 2}], "", "none"])
        self.assertTrue([i for i in V.list_items(self.vault, self.work, ANA)["items"] if i["name"] == "101-PLATE"][0]["mine"])

    def test_find_knows_a_library_part_by_the_end_of_its_step_name(self):
        V.checkin(self.vault, [{"name": "Washer DIN 9021 - 4.3", "item": {"kind": "purchased", "name": "Washer DIN 9021 - 4.3"}}], by="x")
        self.assertEqual(V.find_item(self.vault, "plain washer large_din_Washer DIN 9021 - 4.3 v1")["name"], "Washer DIN 9021 - 4.3")
        self.assertIsNone(V.find_item(self.vault, "something else"))


if __name__ == "__main__":
    unittest.main()
