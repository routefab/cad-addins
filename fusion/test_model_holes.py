# -*- coding: utf-8 -*-
"""Threads and countersinks of a part are read from the Fusion model itself, the same way as from the
SolidWorks model. No Fusion needed: faces and features are plain stand-ins.
Run (from the project folder):  python fusion/test_model_holes.py
"""
import os
import sys
import tempfile
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from test_routefab_addin import load_addin                        # noqa: E402
from test_assembly_send import Coll, Comp, make_vault, model, ro_vault       # noqa: E402


def P(x, y, z):
    return types.SimpleNamespace(x=x, y=y, z=z)


def _face(geometry, rings, point, normal):
    """A face: its surface, its round edges (centre, radius) and one point with the normal there."""
    edges = Coll(types.SimpleNamespace(geometry=types.SimpleNamespace(center=P(*c), radius=r)) for c, r in rings)
    return types.SimpleNamespace(geometry=geometry, edges=edges, pointOnFace=P(*point),
                                 evaluator=types.SimpleNamespace(getNormalAtPoint=lambda p: (True, P(*normal))))


def cyl(r, x, y, z0, z1, hole=True):
    """A cylindrical face around the Z line through (x, y), from z0 to z1 (cm). hole False - the outside of a pin."""
    g = types.SimpleNamespace(origin=P(x, y, 0.0), axis=P(0.0, 0.0, 1.0), radius=r)
    return _face(g, [((x, y, z0), r), ((x, y, z1), r)], (x + r, y, (z0 + z1) / 2.0), (-1.0, 0.0, 0.0) if hole else (1.0, 0.0, 0.0))


def cone(r0, r1, x, y, z0, z1, hole=True):
    """A conical face: radius r0 at z0, r1 at z1."""
    g = types.SimpleNamespace(origin=P(x, y, z0), axis=P(0.0, 0.0, 1.0), radius=r0, halfAngle=0.785)
    n = (-0.7, 0.0, 0.7) if hole else (0.7, 0.0, 0.7)
    return _face(g, [((x, y, z0), r0), ((x, y, z1), r1)], (x + (r0 + r1) / 2.0, y, (z0 + z1) / 2.0), n)


def countersunk(x, y, halves=True):
    """A through hole of 5.4 mm in a 2 mm sheet with a countersink of 9.4 mm - as it comes through STEP (two halves)."""
    one = [cyl(0.27, x, y, 0.0, 0.1), cone(0.27, 0.47, x, y, 0.1, 0.2)]
    return one + one if halves else one


def part(faces=(), threads=None):
    """A component with one body of those faces and those thread features."""
    comp = Comp("P")
    comp.bRepBodies = Coll([types.SimpleNamespace(isSheetMetal=False, material=None, faces=Coll(faces))])
    if threads is not None:
        comp.features = types.SimpleNamespace(threadFeatures=Coll(threads))
    return comp


def thread(designation, faces=(), internal=True, suppressed=False, hole=None):
    info = types.SimpleNamespace(threadDesignation=designation, isInternal=internal)
    return types.SimpleNamespace(threadInfo=info, faces=Coll(faces), isSuppressed=suppressed, hole=hole)


def tapped(r, x, y):
    """The two half faces of one tapped hole."""
    return [cyl(r, x, y, 0.0, 0.2), cyl(r, x, y, 0.0, 0.2)]


class ThreadSize(unittest.TestCase):
    def setUp(self):
        self.m = load_addin()

    def test_the_coarse_pitch_is_not_written(self):
        self.assertEqual(self.m.thread_size("M4x0.7"), "M4")
        self.assertEqual(self.m.thread_size("M2.5x0.45"), "M2.5")
        self.assertEqual(self.m.thread_size("M8x1.25"), "M8")

    def test_a_fine_pitch_stays_in_the_name(self):
        self.assertEqual(self.m.thread_size("M8x1"), "M8x1")

    def test_what_is_not_metric_is_passed_as_fusion_names_it(self):
        self.assertEqual(self.m.thread_size("1/4-20 UNC"), "1/4-20 UNC")
        self.assertEqual(self.m.thread_size(""), "")


class Countersinks(unittest.TestCase):
    def setUp(self):
        self.m = load_addin()

    def holes(self, faces):
        return self.m.model_holes(part(faces, threads=[]))

    def test_every_hole_with_a_cone_is_one_countersink(self):
        faces = []
        for i in range(8):
            faces += countersunk(float(i), 0.0)
        faces += [cyl(0.255, 20.0, 0.0, 0.0, 0.2), cyl(0.255, 21.0, 0.0, 0.0, 0.2)]      # plain holes
        self.assertEqual(self.holes(faces)["countersinks"], 8)

    def test_plain_holes_are_not_countersinks(self):
        self.assertEqual(self.holes([cyl(0.255, 0.0, 0.0, 0.0, 0.2), cyl(0.3575, 3.0, 0.0, 0.0, 0.2)])["countersinks"], 0)

    def test_a_hole_made_in_fusion_comes_as_whole_faces(self):
        self.assertEqual(self.holes(countersunk(0.0, 0.0, halves=False))["countersinks"], 1)

    def test_the_drill_point_of_a_blind_hole_is_not_a_countersink(self):
        # the cone at the bottom is never wider than the hole itself
        self.assertEqual(self.holes([cyl(0.25, 0.0, 0.0, 0.0, 1.0), cone(0.0, 0.25, 0.0, 0.0, -0.15, 0.0)])["countersinks"], 0)

    def test_a_countersink_through_the_whole_sheet_leaves_no_cylinder(self):
        # a real part: 5.4 -> 9.4 mm at 90 degrees in a 2 mm sheet - the cone is the whole hole
        faces = []
        for i in range(8):
            faces += [cone(0.27, 0.47, float(i), 0.0, 0.0, 0.2), cone(0.27, 0.47, float(i), 0.0, 0.0, 0.2)]
        self.assertEqual(self.holes(faces)["countersinks"], 8)

    def test_the_flat_tip_of_a_blind_hole_is_not_a_countersink(self):
        self.assertEqual(self.holes([cyl(0.25, 0.0, 0.0, 0.0, 1.0), cone(0.1, 0.25, 0.0, 0.0, -0.1, 0.0)])["countersinks"], 0)

    def test_the_chamfer_of_a_pin_is_not_a_countersink(self):
        self.assertEqual(self.holes([cyl(0.5, 0.0, 0.0, 0.0, 2.0, hole=False), cone(0.5, 0.4, 0.0, 0.0, 2.0, 2.1, hole=False)])["countersinks"], 0)

    def test_two_walls_on_one_axis_are_two_countersinks(self):
        near = countersunk(0.0, 0.0)
        far = [cyl(0.27, 0.0, 0.0, 4.0, 4.1), cone(0.27, 0.47, 0.0, 0.0, 4.1, 4.2)]
        self.assertEqual(self.holes(near + far)["countersinks"], 2)

    def test_a_hole_countersunk_from_both_sides_is_two(self):
        faces = [cone(0.47, 0.27, 0.0, 0.0, 0.0, 0.1), cyl(0.27, 0.0, 0.0, 0.1, 0.3), cone(0.27, 0.47, 0.0, 0.0, 0.3, 0.4)]
        self.assertEqual(self.holes(faces)["countersinks"], 2)

    def test_the_bodies_of_the_part_are_all_read(self):
        comp = part(countersunk(0.0, 0.0), threads=[])
        comp.bRepBodies.append(types.SimpleNamespace(isSheetMetal=False, material=None, faces=Coll(countersunk(9.0, 0.0))))
        self.assertEqual(self.m.model_holes(comp)["countersinks"], 2)


class Threads(unittest.TestCase):
    def setUp(self):
        self.m = load_addin()

    def test_one_thread_feature_over_four_holes(self):
        faces = tapped(0.10375, 0.0, 0.0) + tapped(0.10375, 2.0, 0.0) + tapped(0.10375, 4.0, 0.0) + tapped(0.10375, 6.0, 0.0)
        got = self.m.model_holes(part(faces, threads=[thread("M2.5x0.45", faces)]))
        self.assertEqual(got["threads"], [{"size": "M2.5", "count": 4}])

    def test_features_of_one_size_add_up_and_sizes_stay_apart(self):
        a, b, c = tapped(0.165, 0.0, 0.0), tapped(0.165, 2.0, 0.0), tapped(0.25, 5.0, 0.0)
        got = self.m.model_holes(part(a + b + c, threads=[thread("M4x0.7", a), thread("M4x0.7", b), thread("M6x1", c)]))
        self.assertEqual(got["threads"], [{"size": "M4", "count": 2}, {"size": "M6", "count": 1}])

    def test_a_thread_on_a_pin_is_not_a_tapped_hole(self):
        got = self.m.model_holes(part([], threads=[thread("M6x1", [cyl(0.3, 0.0, 0.0, 0.0, 1.0, hole=False)], internal=False)]))
        self.assertEqual(got["threads"], [])

    def test_a_suppressed_feature_is_not_there(self):
        got = self.m.model_holes(part([], threads=[thread("M4x0.7", tapped(0.165, 0.0, 0.0), suppressed=True)]))
        self.assertEqual(got["threads"], [])

    def test_a_tapped_hole_of_the_hole_command_gives_its_faces_through_the_hole(self):
        sides = tapped(0.165, 0.0, 0.0) + tapped(0.165, 3.0, 0.0)
        hole = types.SimpleNamespace(sideFaces=Coll(sides))
        got = self.m.model_holes(part(sides, threads=[thread("M4x0.7", [], hole=hole)]))
        self.assertEqual(got["threads"], [{"size": "M4", "count": 2}])

    def test_a_tapped_hole_whose_thread_is_not_among_the_thread_features_is_read_from_the_hole(self):
        # Fusion keeps the thread of a tapped hole out of the timeline; should it be missing from the list of thread
        # features as well, the hole feature still shows it
        faces = tapped(0.165, 0.0, 0.0) + tapped(0.165, 2.0, 0.0)
        hole = types.SimpleNamespace(isSuppressed=False, sideFaces=Coll(faces))
        hole.thread = thread("M4x0.7", hole=hole)
        comp = part(faces, [])
        comp.features.holeFeatures = Coll([hole, types.SimpleNamespace(isSuppressed=False, thread=None)])
        self.assertEqual(self.m.model_holes(comp)["threads"], [{"size": "M4", "count": 2}])

    def test_a_tapped_hole_listed_both_ways_is_counted_once(self):
        faces = tapped(0.165, 0.0, 0.0)
        hole = types.SimpleNamespace(isSuppressed=False, sideFaces=Coll(faces))
        hole.thread = thread("M4x0.7", hole=hole)
        comp = part(faces, [hole.thread])
        comp.features.holeFeatures = Coll([hole])
        self.assertEqual(self.m.model_holes(comp)["threads"], [{"size": "M4", "count": 1}])

    def test_a_suppressed_tapped_hole_is_not_there(self):
        faces = tapped(0.165, 0.0, 0.0)
        hole = types.SimpleNamespace(isSuppressed=True, sideFaces=Coll(faces))
        hole.thread = thread("M4x0.7", hole=hole)
        comp = part(faces, [])
        comp.features.holeFeatures = Coll([hole])
        self.assertEqual(self.m.model_holes(comp)["threads"], [])

    def test_a_feature_whose_faces_cannot_be_read_still_counts_once_and_says_so(self):
        got = self.m.model_holes(part([], threads=[thread("M4x0.7", [])]))
        self.assertEqual(got["threads"], [{"size": "M4", "count": 1}])
        self.assertTrue(any("M4" in n for n in got["notes"]), got["notes"])


class NothingToRead(unittest.TestCase):
    def test_a_component_fusion_does_not_let_us_read_gives_nothing_and_never_fails(self):
        m = load_addin()
        self.assertIsNone(m.model_holes(Comp("X")))          # no faces, no features at all


class InTheDocument(unittest.TestCase):
    """What goes to RouteFab: the holes the model in Fusion shows, and nothing the vault says about them."""
    def setUp(self):
        self.m = load_addin()
        self.m.LOG_PATH = os.path.join(tempfile.mkdtemp(prefix="lc-log-"), "fusion-addin.log")
        self.vault = ro_vault(make_vault(os.path.join(tempfile.mkdtemp(prefix="lc-vault-"), "v")))
        self.design, self.c = model()

    def item(self, name, vault=None):
        nodes, root = self.m.asm_tree(self.design.rootComponent)
        doc, _info = self.m.asm_doc(nodes, root, vault)
        return [i for i in doc["items"] if i["name"] == name][0]

    def give(self, comp, faces=(), threads=()):
        comp.bRepBodies = Coll([types.SimpleNamespace(isSheetMetal=False, material=None, faces=Coll(faces))])
        comp.features = types.SimpleNamespace(threadFeatures=Coll(threads))

    def test_threads_and_countersinks_are_the_ones_of_the_model(self):
        faces = tapped(0.165, 0.0, 0.0) + tapped(0.165, 2.0, 0.0) + tapped(0.165, 4.0, 0.0) + countersunk(8.0, 0.0)
        self.give(self.c["plate"], faces, [thread("M4x0.7", faces[:6])])          # the vault says M4 x2 and no countersink
        item = self.item("101-PLATE", self.vault)
        self.assertEqual(item["threads"], [{"size": "M4", "count": 3}])
        self.assertEqual(item["countersinks"], 1)

    def test_what_the_model_does_not_show_is_not_taken_from_the_vault(self):
        self.give(self.c["plate"], [cyl(0.165, 0.0, 0.0, 0.0, 0.2)], [])          # an imported body: plain holes only
        item = self.item("101-PLATE", self.vault)                                 # the vault says M4 x2
        self.assertNotIn("threads", item)
        self.assertNotIn("countersinks", item)

    def test_any_made_part_gets_them_from_the_model(self):
        faces = tapped(0.25, 0.0, 0.0) + countersunk(3.0, 0.0) + countersunk(5.0, 0.0)
        self.give(self.c["block"], faces, [thread("M6x1", faces[:2])])
        item = self.item("130-BLOCK")
        self.assertEqual(item["threads"], [{"size": "M6", "count": 1}])
        self.assertEqual(item["countersinks"], 2)

    def test_a_purchased_part_is_not_searched_for_holes(self):
        self.give(self.c["nut"], countersunk(0.0, 0.0), [thread("M4x0.7", tapped(0.165, 0.0, 0.0))])
        self.c["nut"].isLibraryItem = True                                        # a part of Fusion's fastener library
        item = self.item("hex nut_din_900-DIN934 M4")
        self.assertNotIn("threads", item)
        self.assertNotIn("countersinks", item)

    def test_what_was_read_is_written_to_the_log(self):
        faces = tapped(0.165, 0.0, 0.0) + countersunk(8.0, 0.0)
        self.give(self.c["plate"], faces, [thread("M4x0.7", faces[:2])])
        self.item("101-PLATE")
        with open(self.m.LOG_PATH, "r", encoding="utf-8") as f:
            text = f.read()
        self.assertIn("101-PLATE", text)
        self.assertIn("M4 x1", text)
        self.assertIn("countersinks 1", text)
        self.assertNotIn("vault", text)


if __name__ == "__main__":
    unittest.main(verbosity=1)
