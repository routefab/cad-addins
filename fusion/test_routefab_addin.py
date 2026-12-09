# -*- coding: utf-8 -*-
"""Tests of the Fusion add-in (fusion/RouteFab/RouteFab.py) without Fusion: `adsk` is replaced by empty modules,
the network (`http`), the windows (`msg` / `warn` / `err` / `ask_text`), the browser and the Fusion geometry are stand-ins.

Checked: the road WITHOUT Odoo (RouteFab only) next to the road WITH Odoo.
Run (from the project folder):  python fusion/test_routefab_addin.py
"""
import importlib.util
import json
import os
import sys
import tempfile
import types
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ADDIN = os.path.join(HERE, "RouteFab", "RouteFab.py")


def _fake_adsk():
    adsk = types.ModuleType("adsk")
    core = types.ModuleType("adsk.core")
    fusion = types.ModuleType("adsk.fusion")
    for name in ("CommandEventHandler", "CommandCreatedEventHandler", "InputChangedEventHandler", "CustomEventHandler"):
        setattr(core, name, type(name, (object,), {}))
    adsk.core, adsk.fusion = core, fusion
    sys.modules["adsk"], sys.modules["adsk.core"], sys.modules["adsk.fusion"] = adsk, core, fusion


def load_addin():
    _fake_adsk()
    spec = importlib.util.spec_from_file_location("routefab_addin_under_test", ADDIN)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


class _Coll(list):
    """A Fusion collection: .count and .item(i)."""
    @property
    def count(self):
        return len(self)

    def item(self, i):
        return self[i]


class Comp(object):
    """One sheet metal part: a component without children and with one sheet metal body."""
    def __init__(self, name="Bracket v3", part_number="LC-100"):
        self.name = name
        self.id = "id:" + name
        self.partNumber = part_number
        self.occurrences = _Coll()
        self.bRepBodies = _Coll([types.SimpleNamespace(isSheetMetal=True, material=None)])
        self.physicalProperties = types.SimpleNamespace(mass=0.4, area=250.0)   # kg, cm2


class Inputs(object):
    """The command window: the added inputs are counted (0 = no window, the command runs at once)."""
    def __init__(self):
        self.added = []
        self.radio = {}            # id of a radio group -> [(text, selected or not)]

    def __getattr__(self, name):
        if not name.startswith("add"):
            raise AttributeError(name)

        def add(*a, **k):
            self.added.append((name, a))
            items = self.radio.setdefault(a[0], []) if name == "addRadioButtonGroupCommandInput" else None
            add_item = (lambda text, selected, *x: items.append((text, selected))) if items is not None else (lambda *x, **y: None)
            return types.SimpleNamespace(listItems=types.SimpleNamespace(add=add_item), maximumVisibleRows=0,
                                         selectedRow=-1, clear=lambda: None, addCommandInput=lambda *x: None)
        return add


class Event(object):
    def __init__(self):
        self.handlers = []

    def add(self, h):
        self.handlers.append(h)


class Cmd(object):
    def __init__(self):
        self.commandInputs = Inputs()
        self.execute = Event()
        self.inputChanged = Event()
        self.okButtonText = ""

    def setDialogMinimumSize(self, w, h):
        pass


class World(object):
    """The add-in in a stand-in environment. `settings` - what fusion-settings.json would hold."""
    JOB_URL = "https://laser.ucase.eu/app?lcjob=JOB123"

    def __init__(self, settings, comp=None, job_status=200, job_resp=None):
        m = self.m = load_addin()
        self.comp = comp or Comp()
        self.settings = dict(m.DEFAULTS)
        self.settings.update(settings)
        self.http_calls = []       # (method, url, body)
        self.odoo_calls = []       # (model, method)
        self.dialogs = []          # (kind, text)
        self.prompts = []          # the questions of ask_text
        self.opened = []           # addresses opened in the browser
        self.settings_opened = 0
        self.started = []          # ids of the commands the add-in started itself
        self.attributes = None
        self.job_status = job_status
        self.job_resp = job_resp
        self.latest = None         # the answer of /addins/version: (status, dict) or None = the server cannot be reached
        self.now = 1800000000.0    # controlled time (seconds)
        self.asked = []            # the questions of ask_yes_no
        self.answer = True         # what the user answers
        self.shapes = {}           # what RouteFab says about a STEP by its name: {"shape", "thickness"}; unnamed - "no"
        self.shape_status = 200    # the status of RouteFab's /shape
        w = self
        fd, self.state_path = tempfile.mkstemp(suffix=".json", prefix="lc-update-")
        os.close(fd)
        os.remove(self.state_path)
        m.UPDATE_STATE_PATH = self.state_path
        m._now = lambda: w.now
        m._run_in_background = lambda fn: fn()

        m.load_settings = lambda: dict(w.settings)
        self.saved = None          # the settings saved last
        m.save_settings = lambda s: setattr(w, "saved", dict(s))

        def http(method, url, body=None, headers=None, timeout=600):
            w.http_calls.append((method, url, body))
            if url.endswith("/addins/version"):
                if w.latest is None:
                    return 0, "timeout"
                return w.latest[0], json.dumps(w.latest[1])
            if url.endswith("/session"):
                return 200, json.dumps({"token": "TOKEN"})
            if url.endswith("/job"):
                return w.job_status, w.job_resp if w.job_resp is not None else json.dumps({"id": "JOB123", "url": w.JOB_URL})
            if "/job/" in url and url.endswith("/step"):
                return 200, "{}"
            if url.endswith("/shape"):
                if w.shape_status != 200:
                    return w.shape_status, "{}"
                return 200, json.dumps(w.shapes.get(body.get("name"), {"shape": "no", "thickness": 0}))
            if url.endswith("/quote"):
                return 200, json.dumps({"parts": [{"netKgPerPart": 1.25, "usedKgPerPart": 1.6, "secPerPart": 42,
                                                    "pricePerPart": 3.1, "partsPerSheet": 12, "algo": "grid"}]})
            raise AssertionError("unexpected request: %s %s" % (method, url))
        m.http = http

        def odoo_call(s, model, method, kwargs):
            w.odoo_calls.append((model, method))
            return []
        m.odoo_call = odoo_call

        m.msg = lambda text, title="RouteFab", icon=None: w.dialogs.append(("msg", text))
        m.warn = lambda text, title="RouteFab": w.dialogs.append(("warn", text))
        m.err = lambda text, title="RouteFab": w.dialogs.append(("err", text))

        def ask_yes_no(text, title="RouteFab"):
            w.asked.append(text)
            return w.answer
        m.ask_yes_no = ask_yes_no

        def ask_text(prompt, default=""):
            w.prompts.append(prompt)
            return default or "ASKED"
        m.ask_text = ask_text

        m.webbrowser = types.SimpleNamespace(open=lambda url: w.opened.append(url))
        m.get_design = lambda: object()
        m.find_sheet_metal = lambda design, allow_solid=False: (w.comp, object())
        m.ensure_flat_pattern = lambda comp, body: object()
        m.sheet_thickness_mm = lambda comp, fp: 2.0
        m.body_material_name = lambda body: "Steel"

        def export_flat_dxf(design, fp, path):
            with open(path, "w", encoding="utf-8") as f:
                f.write("0\nSECTION\n0\nENDSEC\n0\nEOF\n")
            return True
        m.export_flat_dxf = export_flat_dxf

        def set_attributes(comp, values):
            w.attributes = values
        m.set_attributes = set_attributes

        # A single part goes the same road as an assembly: Fusion "exports" the STEP, the log goes to a temporary place.
        self.exported = []

        def export_step(design, comp, path):
            w.exported.append(comp.name)
            with open(path, "w", encoding="utf-8") as f:
                f.write("ISO-10303-21; " + comp.name)
            return True
        m.export_step = export_step
        m.LOG_PATH = os.path.join(tempfile.mkdtemp(prefix="lc-log-"), "fusion-addin.log")

        # Fusion "opens" a drawing of its own storage and "exports" it as PDF.
        self.drawn = []            # names of the drawings Fusion made into PDF

        def export_drawing_pdf(data_file, path):
            w.drawn.append(data_file.name)
            with open(path, "wb") as f:
                f.write(b"%PDF-" + data_file.name.encode("utf-8"))
            return True
        m.export_drawing_pdf = export_drawing_pdf

        # Fusion's custom events: a fired one reaches its handler when Fusion is idle again - after the command (idle()).
        self.later = []
        events = {}

        def register(event_id):
            events[event_id] = Event()
            return events[event_id]

        def fire(event_id, info=""):
            w.later.append(events[event_id])
            return True
        m._app = types.SimpleNamespace(registerCustomEvent=register, fireCustomEvent=fire, unregisterCustomEvent=lambda event_id: True)
        m.start_later()

        class Progress(object):
            def __init__(self, title):
                pass

            def __call__(self, pct, text):
                pass

            def hide(self):
                pass
        m._Progress = Progress

        def start_cmd(cid):
            w.started.append(cid)
            if cid == m.CMD_SETTINGS_ID:
                w.settings_opened += 1
        m._ui = types.SimpleNamespace(
            commandDefinitions=types.SimpleNamespace(itemById=lambda cid: types.SimpleNamespace(execute=lambda: start_cmd(cid))),
            messageBox=lambda text, *a: w.dialogs.append(("crash", text)))

    def click_send(self):
        """The "Send" button: commandCreated, and when the window has no inputs Fusion calls execute at once."""
        cmd = self.cmd = Cmd()
        self.m.SendCreatedHandler().notify(types.SimpleNamespace(command=cmd))
        if not cmd.commandInputs.added:
            for h in cmd.execute.handlers:
                h.notify(types.SimpleNamespace(command=cmd))
        return self.idle()

    def idle(self):
        """The command is over and Fusion is idle: the custom events that were fired reach their handlers."""
        while self.later:
            for h in self.later.pop(0).handlers:
                h.notify(types.SimpleNamespace(additionalInfo=""))
        return self

    def confirm(self, action_name, mode_name="This is the product", search="", files=None):
        """In the "Send" window the action `action_name` is selected, nothing is picked in the list, OK is pressed.
        `search` - the text left in the search box; `files` - the ticks of the three files (all ticked when not given)."""
        radio = {"action": action_name, "mode": mode_name}
        values = {"search": search}
        values.update(files or {})

        def item(i):
            if i in radio:
                return types.SimpleNamespace(selectedItem=types.SimpleNamespace(name=radio[i]))
            if i == "products":
                return types.SimpleNamespace(selectedRow=-1)
            return types.SimpleNamespace(value=values.get(i, True))
        cmd = types.SimpleNamespace(commandInputs=types.SimpleNamespace(itemById=item))
        for h in self.cmd.execute.handlers:
            h.notify(types.SimpleNamespace(command=cmd))
        return self.idle()

    def started_again(self):
        """Fusion runs the "Send" command the add-in started itself: its window is built anew."""
        cmd = self.cmd = Cmd()
        self.m.SendCreatedHandler().notify(types.SimpleNamespace(command=cmd))
        return self.idle()

    def window(self):
        """What the "Send" window shows: the selected action and mode, the search text, the ticks of the files."""
        inputs = self.cmd.commandInputs
        picked = lambda gid: [n for (n, sel) in inputs.radio[gid] if sel]
        ticks = dict((a[0], a[4]) for (name, a) in inputs.added if name == "addBoolValueInput" and a[0].startswith("f_"))
        search = [a[2] for (name, a) in inputs.added if name == "addStringValueInput" and a[0] == "search"][0]
        return {"action": picked("action"), "mode": picked("mode"), "search": search, "files": ticks}

    def posts(self, suffix):
        return [b for (meth, url, b) in self.http_calls if url.endswith(suffix)]

    def texts(self, kind):
        return [t for (k, t) in self.dialogs if k == kind]


LC = {"LC_PID": 7, "LC_KEY": "secret-key"}
ODOO = {"ODOO_URL": "https://x.odoo.com", "ODOO_API_KEY": "odoo-key"}


class WithoutOdoo(unittest.TestCase):
    def test_job_goes_to_routefab_and_odoo_is_never_called(self):
        w = World(LC).click_send()
        self.assertEqual(w.texts("crash"), [])
        self.assertEqual(w.odoo_calls, [])
        self.assertEqual(w.cmd.commandInputs.added, [], "without Odoo there must be no product list window")
        jobs = w.posts("/job")
        self.assertEqual(len(jobs), 1)
        job = jobs[0]
        self.assertNotIn("odoo", job)
        self.assertEqual(job["source"], "Fusion")
        # One road: the part travels as a product made of one part - the name from the component,
        # the number (Part Number) in its data, the STEP with it.
        self.assertEqual(job["number"], "Bracket")
        part = job["parts"][0]
        self.assertNotIn("odooProductId", part)
        self.assertEqual((part["id"], part["material"], part["thicknessMm"]), ("Bracket", "Steel", 2.0))
        self.assertIn("EOF", part["dxf"])
        asm = job["assembly"]
        root = [i for i in asm["items"] if i["id"] == asm["root"]][0]
        self.assertEqual((root["kind"], root["number"], root["sheet"]["thicknessMm"]), ("sheet", "LC-100", 2.0))
        self.assertEqual([b["name"] for b in w.posts("/step")], ["Bracket.step"])
        self.assertEqual(w.opened, [World.JOB_URL])
        self.assertEqual(w.texts("err") + w.texts("warn"), [])
        self.assertEqual(len(w.texts("msg")), 1)
        self.assertNotIn("Odoo", w.texts("msg")[0], "without Odoo the user is not offered 'Save to Odoo'")

    def test_part_number_is_not_asked_for_and_not_changed(self):
        for part_number in ("Bracket v3", "", "2026-11-12 10.33.01"):   # = the name, empty, the mark of an unsaved document
            comp = Comp("Bracket v3", part_number)
            w = World(LC, comp).click_send()
            self.assertEqual(w.prompts, [], "without Odoo the Part Number is not needed (%r)" % part_number)
            self.assertEqual(comp.partNumber, part_number)
            self.assertEqual(w.posts("/job")[0]["parts"][0]["id"], "Bracket")   # the name without the Fusion version "v3"

    def test_unsaved_component_without_any_name_still_gets_an_id(self):
        w = World(LC, Comp("2026-11-12 10.33.01", "2026-11-12 10.33.01")).click_send()
        self.assertEqual(w.prompts, [])
        self.assertEqual(w.posts("/job")[0]["parts"][0]["id"], "part")

    def test_quote_without_browser_shows_numbers_and_writes_nothing_to_odoo(self):
        s = dict(LC)
        s["OPEN_APP"] = False
        w = World(s).click_send()
        self.assertEqual(w.texts("crash") + w.texts("err"), [])
        self.assertEqual(len(w.posts("/quote")), 1)
        self.assertEqual(w.posts("/job"), [])
        self.assertEqual(w.odoo_calls, [])
        self.assertEqual(w.opened, [])
        self.assertEqual(w.attributes["LC_NetKg"], 1.25)
        self.assertIn("1.25", w.texts("msg")[0])
        self.assertNotIn("Odoo", w.texts("msg")[0])

    def test_free_plan_gets_a_plain_message(self):
        w = World(LC, job_status=403, job_resp=json.dumps({"error": "plan: sending to RouteFab (nesting) needs the Basic plan"})).click_send()
        self.assertEqual(w.opened, [])
        self.assertIn("Basic plan", w.texts("err")[0])


class Solid(Comp):
    """A part that is not Fusion sheet metal: one plain solid body (opened from the vault, or imported)."""
    def __init__(self, name="Rack v2", part_number="LC-200", bodies=1):
        Comp.__init__(self, name, part_number)
        self.bRepBodies = _Coll([types.SimpleNamespace(isSheetMetal=False, material=None) for _ in range(bodies)])


class PlainSolid(unittest.TestCase):
    """A part without a Fusion sheet metal body is sent too: as a product of one part, with its STEP."""

    def world(self, settings):
        comp = Solid()
        w = World(settings, comp)

        def find(design, allow_solid=False):
            if allow_solid:
                return comp, None
            w.m.err("No sheet metal body found")
            return None, None
        w.m.find_sheet_metal = find
        return w

    def test_it_goes_to_routefab_with_its_step_and_without_a_flat_pattern(self):
        w = self.world(LC).click_send()
        self.assertEqual(w.texts("err") + w.texts("crash"), [])
        job = w.posts("/job")[0]
        self.assertEqual(job["parts"], [])
        root = [i for i in job["assembly"]["items"] if i["id"] == job["assembly"]["root"]][0]
        self.assertEqual([root["name"], root["kind"] == "sheet"], ["Rack", False])
        self.assertEqual([b["name"] for b in w.posts("/step")], ["Rack.step"])
        self.assertEqual(w.opened, [World.JOB_URL])

    def test_the_quote_without_the_browser_still_needs_a_sheet_metal_body(self):
        s = dict(LC)
        s["OPEN_APP"] = False
        w = self.world(s).click_send()
        self.assertIn("No sheet metal body", w.texts("err")[0])
        self.assertEqual(w.posts("/quote") + w.posts("/job"), [])

    def test_finding_the_part(self):
        m = load_addin()
        said = []
        m.err = lambda text, title="": said.append(text)
        m._ui = types.SimpleNamespace(activeSelections=_Coll())
        solid = Solid()
        design = types.SimpleNamespace(rootComponent=solid, allComponents=_Coll([solid]))
        self.assertEqual(m.find_sheet_metal(design, allow_solid=True), (solid, None))
        self.assertEqual(said, [])
        self.assertEqual(m.find_sheet_metal(design), (None, None))           # the roads that make the flat pattern themselves
        self.assertIn("No sheet metal body", said[0])
        sheet = Comp()
        self.assertEqual(m.find_sheet_metal(types.SimpleNamespace(rootComponent=sheet, allComponents=_Coll([sheet])), allow_solid=True),
                         (sheet, sheet.bRepBodies[0]))                       # a sheet metal body is still what is looked for first
        # a document that wraps the part in one component (an opened STEP): that component is the part
        outer = Solid("Untitled", "", bodies=0)
        del said[:]
        self.assertEqual(m.find_sheet_metal(types.SimpleNamespace(rootComponent=outer, allComponents=_Coll([outer, solid])), allow_solid=True), (solid, None))
        empty = types.SimpleNamespace(rootComponent=outer, allComponents=_Coll([outer]))
        self.assertEqual(m.find_sheet_metal(empty, allow_solid=True), (None, None))
        self.assertIn("no solid body", said[0])


class NotSetUp(unittest.TestCase):
    def test_nothing_filled_explains_both_ways_and_opens_settings(self):
        w = World({}).click_send()
        self.assertEqual(w.http_calls, [])
        self.assertEqual(w.odoo_calls, [])
        self.assertEqual(w.settings_opened, 1)
        text = " ".join(w.texts("warn"))
        self.assertIn("LC_KEY", text)
        self.assertIn("ODOO_URL", text)

    def test_half_filled_odoo_is_a_mistake_not_the_routefab_only_path(self):
        s = dict(LC)
        s["ODOO_URL"] = "https://x.odoo.com"          # the key is forgotten
        w = World(s).click_send()
        self.assertEqual(w.http_calls, [])
        self.assertEqual(w.settings_opened, 1)
        self.assertIn("ODOO_API_KEY", " ".join(w.texts("warn")))


class WithOdoo(unittest.TestCase):
    def test_odoo_path_is_unchanged_product_lookup_and_picker(self):
        s = dict(LC)
        s.update(ODOO)
        w = World(s).click_send()
        self.assertEqual(w.texts("crash"), [])
        self.assertIn(("product.product", "search_read"), w.odoo_calls)
        self.assertTrue(w.cmd.commandInputs.added, "with Odoo the product list window is shown")
        self.assertEqual(w.http_calls, [], "nothing is sent to RouteFab until the window is confirmed")

    def _dialog(self, extra=None):
        s = dict(LC)
        s.update(ODOO)
        s.update(extra or {})
        w = World(s).click_send()
        return w, w.cmd.commandInputs.radio["action"]

    def test_dialog_offers_routefab_only_next_to_the_two_odoo_ways(self):
        w, actions = self._dialog()
        names = [n for (n, sel) in actions]
        self.assertEqual(len(names), 3)
        self.assertEqual(len([n for n in names if n.startswith("Send to RouteFab only")]), 1)
        self.assertEqual(len([n for n in names if n.startswith("Send to RouteFab and Odoo")]), 1)
        self.assertEqual(len([n for n in names if n.startswith("Send files")]), 1)
        self.assertEqual([sel for (n, sel) in actions].count(True), 1)

    def test_routefab_only_choice_sends_the_job_and_leaves_odoo_alone(self):
        # The Odoo address and key are set, but the user chose "RouteFab only" in the window: the product is neither searched nor created.
        w, actions = self._dialog()
        only = [n for (n, sel) in actions if n.startswith("Send to RouteFab only")][0]
        del w.odoo_calls[:]        # opening the window already read Odoo for the product list; after the choice - no more
        w.confirm(only)
        self.assertEqual(w.texts("crash") + w.texts("err"), [], "no row has to be picked in the list")
        self.assertEqual(w.odoo_calls, [])
        jobs = w.posts("/job")
        self.assertEqual(len(jobs), 1)
        self.assertNotIn("odoo", jobs[0])
        self.assertNotIn("odooProductId", jobs[0]["parts"][0])
        self.assertEqual(w.opened, [World.JOB_URL])
        self.assertNotIn("Odoo", w.texts("msg")[0])
        self.assertEqual(w.saved["SEND_MODE"], "routefab-only")

    def test_last_choice_routefab_only_is_preselected_next_time(self):
        w, actions = self._dialog({"SEND_MODE": "routefab-only"})
        self.assertEqual([n for (n, sel) in actions if sel][0][:21], "Send to RouteFab only")

    def test_choice_stored_by_an_earlier_version_is_still_preselected(self):
        w, actions = self._dialog({"SEND_MODE": "lasercam-only"})
        self.assertEqual([n for (n, sel) in actions if sel][0][:21], "Send to RouteFab only")
        w, actions = self._dialog({"SEND_MODE": "lasercam"})
        self.assertTrue([n for (n, sel) in actions if sel][0].startswith("Send to RouteFab and Odoo"))

    def test_routefab_and_odoo_choice_still_needs_a_product_row(self):
        w, actions = self._dialog()
        both = [n for (n, sel) in actions if n.startswith("Send to RouteFab and Odoo")][0]
        w.confirm(both)
        self.assertIn("Select a product row", " ".join(w.texts("err")))
        self.assertEqual(w.posts("/job"), [])

    # Fusion closes the window when "Send" is pressed. A window that was turned down comes back as it was left.
    def _turned_down(self, mode="Use as template", search="cover", files=None, action="Send to RouteFab and Odoo"):
        w, actions = self._dialog()
        name = [n for (n, sel) in actions if n.startswith(action)][0]
        w.confirm(name, mode, search=search, files=files)
        return w

    def test_window_turned_down_for_a_missing_row_is_shown_again(self):
        w = self._turned_down()
        self.assertEqual(len(w.texts("err")), 1)
        self.assertEqual(w.started, [w.m.CMD_SEND_ID])

    def test_window_shown_again_keeps_what_was_chosen(self):
        w = self._turned_down(files={"f_dxf": True, "f_step": False, "f_cad": False})
        del w.odoo_calls[:]
        seen = w.started_again().window()
        self.assertEqual(w.texts("crash"), [])
        self.assertEqual(len(seen["action"]), 1)
        self.assertTrue(seen["action"][0].startswith("Send to RouteFab and Odoo"))
        self.assertEqual(len(seen["mode"]), 1)
        self.assertTrue(seen["mode"][0].startswith("Use as template"))
        self.assertEqual(seen["search"], "cover")
        self.assertEqual(seen["files"], {"f_dxf": True, "f_step": False, "f_cad": False})
        self.assertEqual(w.odoo_calls, [], "the list read for the first window is shown again, Odoo is not asked twice")

    def test_window_turned_down_for_no_file_is_shown_again_with_the_same_choices(self):
        none = {"f_dxf": False, "f_step": False, "f_cad": False}
        w = self._turned_down(mode="New product", search="", files=none, action="Send files")
        self.assertIn("Tick at least one file", " ".join(w.texts("err")))
        self.assertEqual(w.started, [w.m.CMD_SEND_ID])
        seen = w.started_again().window()
        self.assertTrue(seen["action"][0].startswith("Send files"))
        self.assertTrue(seen["mode"][0].startswith("New product"))
        self.assertEqual(seen["files"], none)

    def test_kept_choices_are_used_once(self):
        w = self._turned_down()
        w.started_again()
        del w.odoo_calls[:]
        seen = w.click_send().window()
        self.assertFalse(seen["mode"][0].startswith("Use as template"))
        self.assertNotEqual(seen["search"], "cover")
        self.assertIn(("product.product", "search_read"), w.odoo_calls)

    def test_kept_choices_are_not_used_for_another_part(self):
        w = self._turned_down()
        w.comp = Comp(name="Cover v1", part_number="LC-200")
        seen = w.started_again().window()
        self.assertFalse(seen["mode"][0].startswith("Use as template"))
        self.assertNotEqual(seen["search"], "cover")

    def test_with_no_product_in_the_list_new_product_is_the_choice(self):
        w, actions = self._dialog()
        self.assertTrue(w.window()["mode"][0].startswith("New product"), "the test Odoo finds nothing: there is no row to pick")

    def test_with_products_in_the_list_the_row_is_the_product(self):
        s = dict(LC)
        s.update(ODOO)
        w = World(s)
        w.m.picker_query = lambda settings, q, limit=60: [{"pid": 5, "tmpl": 9, "code": "LC-100", "name": "Bracket", "bom": False, "sheet": "", "wc": "", "dxf": False}]
        self.assertTrue(w.click_send().window()["mode"][0].startswith("This is the product"))

    def test_a_sent_window_is_not_shown_again(self):
        w, actions = self._dialog()
        only = [n for (n, sel) in actions if n.startswith("Send to RouteFab only")][0]
        w.confirm(only)
        self.assertEqual(w.started, [])


class UpdateCheck(unittest.TestCase):
    """The add-in offers an update when the server knows a newer version. It asks only our server, at most once a day."""
    NEWER = (200, {"version": "99.0.0", "url": "https://github.com/routefab/cad-addins/releases/download/v99.0.0/UCASE-RouteFab-Setup-99.0.0.exe"})

    def world(self, latest):
        w = World(LC)
        w.latest = latest
        return w

    def version_calls(self, w):
        return [u for (meth, u, b) in w.http_calls if u.endswith("/addins/version")]

    def test_first_command_only_checks_second_command_offers_the_download(self):
        w = self.world(self.NEWER)
        w.click_send()
        self.assertEqual(len(self.version_calls(w)), 1)
        self.assertEqual(self.version_calls(w)[0], "https://laser.ucase.eu/api/addins/version")
        self.assertEqual(w.asked, [], "the first time it only learns; the question comes at the end of the next command")
        w.click_send()
        self.assertEqual(len(w.asked), 1)
        self.assertIn("99.0.0", w.asked[0])
        self.assertIn(w.m.SUITE_VERSION, w.asked[0])
        self.assertEqual(w.opened[-1], self.NEWER[1]["url"])
        self.assertEqual(len(self.version_calls(w)), 1, "the server is asked once a day")

    def test_same_or_older_version_is_never_offered(self):
        w = self.world((200, {"version": "0.0.1", "url": "https://github.com/routefab/cad-addins/releases/latest"}))
        w.click_send().click_send()
        self.assertEqual(w.asked, [])
        w2 = self.world((200, {"version": None}))
        w2.click_send().click_send()
        self.assertEqual(w2.asked, [])

    def test_declined_version_is_not_asked_again_for_a_week(self):
        w = self.world(self.NEWER)
        w.answer = False
        w.click_send().click_send()
        self.assertEqual(len(w.asked), 1)
        self.assertNotIn(self.NEWER[1]["url"], w.opened)
        w.now += 6 * 86400
        w.click_send()
        self.assertEqual(len(w.asked), 1)
        w.now += 2 * 86400
        w.click_send()
        self.assertEqual(len(w.asked), 2)

    def test_server_down_or_old_server_changes_nothing(self):
        for latest in (None, (404, {"error": "not found"}), (200, {"version": "bad"})):
            w = self.world(latest)
            w.click_send().click_send()
            self.assertEqual(w.texts("crash") + w.texts("err"), [])
            self.assertEqual(w.asked, [])
            self.assertEqual(len(w.posts("/job")), 2, "the sending works as always")

    def test_foreign_download_address_is_replaced_by_our_releases_page(self):
        w = self.world((200, {"version": "99.0.0", "url": "https://evil.example/setup.exe"}))
        w.click_send().click_send()
        self.assertEqual(w.opened[-1], "https://github.com/routefab/cad-addins/releases/latest")

    def test_download_address_under_the_earlier_repository_address_is_still_ours(self):
        url = "https://github.com/kindiss/lasercam-cad-addins/releases/download/v99.0.0/UCASE-RouteFab-Setup-99.0.0.exe"
        w = self.world((200, {"version": "99.0.0", "url": url}))
        w.click_send().click_send()
        self.assertEqual(w.opened[-1], url)

    def test_check_repeats_after_a_day(self):
        w = self.world((200, {"version": "0.0.1", "url": ""}))
        w.click_send()
        w.now += 23 * 3600
        w.click_send()
        self.assertEqual(len(self.version_calls(w)), 1)
        w.now += 2 * 3600
        w.click_send()
        self.assertEqual(len(self.version_calls(w)), 2)

    def test_check_can_be_switched_off_in_settings(self):
        s = dict(LC)
        s["CHECK_UPDATES"] = False
        w = World(s)
        w.latest = self.NEWER
        w.click_send().click_send()
        self.assertEqual(self.version_calls(w), [], "when switched off the server is not asked at all")
        self.assertEqual(w.asked, [])
        self.assertEqual(len(w.posts("/job")), 2)

    def test_version_comparison_is_numeric(self):
        m = load_addin()
        self.assertGreater(m.version_cmp("1.3.11", "1.3.9"), 0)
        self.assertEqual(m.version_cmp("1.3.11", "1.3.11"), 0)
        self.assertLess(m.version_cmp("1.3.11", "1.4"), 0)


class NumberIsNeverChangedByTheAddin(unittest.TestCase):
    """The add-in must not change the number by itself - it only says that the number differs. Earlier,
    picking an Odoo product with another code silently overwrote the Part Number of the component."""

    PICK = {"mode": "product", "pid": 55, "tmpl": 9, "code": "LC-100-BEND"}

    def test_picking_a_product_with_another_code_leaves_the_part_number_and_says_so(self):
        comp = Comp("Bracket v3", "LC-100")
        w = World(dict(LC, **ODOO), comp)
        pid, tmpl, number, created, template_tmpl = w.m._resolve_product(w.settings, comp, "Bracket", "LC-100", dict(self.PICK))
        self.assertEqual(comp.partNumber, "LC-100", "the Part Number of the component is not changed")
        self.assertEqual((pid, tmpl, number, created), (55, 9, "LC-100-BEND", False), "the sending goes to the picked product")
        told = w.texts("warn") + w.texts("msg")
        self.assertEqual(len(told), 1, "the user is told once")
        self.assertIn('"LC-100"', told[0])
        self.assertIn('"LC-100-BEND"', told[0])
        self.assertIn("NOT changed", told[0])

    def test_the_same_code_says_nothing(self):
        comp = Comp("Bracket v3", "LC-100")
        w = World(dict(LC, **ODOO), comp)
        w.m._resolve_product(w.settings, comp, "Bracket", "LC-100", dict(self.PICK, code="LC-100"))
        self.assertEqual(comp.partNumber, "LC-100")
        self.assertEqual(w.texts("warn") + w.texts("msg"), [])


class WithoutTheVault(unittest.TestCase):
    """The vault is a separate part of the setup: without lcvault.py the add-in must work, only without the vault."""

    def test_the_addin_loads_without_lcvault_and_has_no_vault(self):
        import shutil
        folder = tempfile.mkdtemp()
        shutil.copy(ADDIN, folder)
        kept_module, kept_path = sys.modules.pop("lcvault", None), list(sys.path)
        sys.path[:] = [p for p in sys.path if os.path.abspath(p) != os.path.dirname(ADDIN)]
        try:
            _fake_adsk()
            spec = importlib.util.spec_from_file_location("routefab_addin_without_vault", os.path.join(folder, "RouteFab.py"))
            mod = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(mod)
            self.assertFalse(mod.HAS_VAULT)
            self.assertTrue(issubclass(mod.lcvault.VaultError, Exception))
        finally:
            sys.path[:] = kept_path
            if kept_module is not None:
                sys.modules["lcvault"] = kept_module
        self.assertTrue(load_addin().HAS_VAULT)


class SettingsFolders(unittest.TestCase):
    """The vault folder and the working folder are picked in a folder window, as in the SolidWorks add-in.
    The fields stay ordinary text fields, so a path can still be typed or pasted."""

    def _world(self, shown=None, result=0):
        w = World({"PDM_VAULT": "", "PDM_WORKDIR": ""})
        m = w.m
        m.adsk.core.DialogResults = types.SimpleNamespace(DialogOK=0, DialogCancel=1)
        dialogs = []

        def create():
            d = types.SimpleNamespace(title="", initialDirectory="", folder=shown or "", showDialog=lambda: result)
            dialogs.append(d)
            return d
        m._ui = types.SimpleNamespace(createFolderDialog=create, messageBox=lambda text: w.dialogs.append(("box", text)))
        return w, m, dialogs

    def _click(self, m, button, fields):
        handler = m.SettingsInputChangedHandler()
        handler.notify(types.SimpleNamespace(input=types.SimpleNamespace(id=button),
                                             inputs=types.SimpleNamespace(itemById=lambda i: fields.get(i))))

    def test_each_folder_field_has_its_button_right_after_it(self):
        w, m, _ = self._world()
        cmd = Cmd()
        m.SettingsCreatedHandler().notify(types.SimpleNamespace(command=cmd))
        ids = [a[0] for _name, a in cmd.commandInputs.added]
        for key in ("PDM_VAULT", "PDM_WORKDIR"):
            self.assertEqual(ids[ids.index(key) + 1], key + "_pick")
        buttons = [a for name, a in cmd.commandInputs.added if a[0].endswith("_pick")]
        self.assertEqual(len(buttons), 2)
        for a in buttons:
            self.assertFalse(a[2], "a button, not a tick box")
        self.assertEqual(len(cmd.inputChanged.handlers), 1)
        self.assertEqual(w.dialogs, [])

    def test_the_button_puts_the_chosen_folder_into_its_own_field(self):
        w, m, dialogs = self._world(shown="D:/Vault")
        fields = {"PDM_VAULT": types.SimpleNamespace(value=""), "PDM_WORKDIR": types.SimpleNamespace(value="C:/typed")}
        self._click(m, "PDM_VAULT_pick", fields)
        self.assertEqual(fields["PDM_VAULT"].value, "D:/Vault")
        self.assertEqual(fields["PDM_WORKDIR"].value, "C:/typed")
        self.assertEqual(len(dialogs), 1)
        self.assertIn("vault", dialogs[0].title.lower())
        self.assertEqual(w.dialogs, [])

    def test_the_folder_window_opens_in_the_folder_the_field_holds(self):
        w, m, dialogs = self._world(shown="D:/Other")
        here = tempfile.mkdtemp()
        fields = {"PDM_WORKDIR": types.SimpleNamespace(value="  " + here + " ")}
        self._click(m, "PDM_WORKDIR_pick", fields)
        self.assertEqual(dialogs[0].initialDirectory, here)
        self.assertIn("working", dialogs[0].title.lower())
        self.assertEqual(fields["PDM_WORKDIR"].value, "D:/Other")

    def test_a_folder_that_does_not_exist_is_not_given_to_the_window(self):
        w, m, dialogs = self._world(shown="D:/Other")
        self._click(m, "PDM_VAULT_pick", {"PDM_VAULT": types.SimpleNamespace(value="Q:/no/such/folder")})
        self.assertEqual(dialogs[0].initialDirectory, "")

    def test_closing_the_folder_window_leaves_the_field_as_it_was(self):
        w, m, dialogs = self._world(shown="D:/Vault", result=1)
        fields = {"PDM_VAULT": types.SimpleNamespace(value="C:/typed")}
        self._click(m, "PDM_VAULT_pick", fields)
        self.assertEqual(fields["PDM_VAULT"].value, "C:/typed")

    def test_another_input_opens_no_folder_window(self):
        w, m, dialogs = self._world(shown="D:/Vault")
        self._click(m, "ODOO_URL", {"ODOO_URL": types.SimpleNamespace(value="x")})
        self.assertEqual(dialogs, [])

    def test_without_the_vault_there_are_no_folder_buttons(self):
        w, m, _ = self._world()
        m.HAS_VAULT = False
        cmd = Cmd()
        m.SettingsCreatedHandler().notify(types.SimpleNamespace(command=cmd))
        ids = [a[0] for _name, a in cmd.commandInputs.added]
        self.assertEqual([i for i in ids if i.startswith("PDM_")], [])


class Naming(unittest.TestCase):
    """Everything is called RouteFab. The earlier name is left only where data written by versions before 1.17 is read,
    and in the names of the Odoo App Store module and Studio fields, which live in the customer's Odoo."""

    def test_panel_window_titles_and_commands_say_routefab(self):
        import inspect
        m = load_addin()
        self.assertEqual(m.PANEL_NAME, "RouteFab")
        for fn in (m.msg, m.warn, m.err, m.ask_yes_no):
            self.assertEqual(inspect.signature(fn).parameters["title"].default, "RouteFab")
        with open(ADDIN, encoding="utf-8") as f:
            src = f.read()
        for new in ('CMD_SEND_ID, "Send to RouteFab"', 'CMD_SETTINGS_ID, "RouteFab Settings"', '"RouteFab Vault", "vault.html"',
                    '"RouteFab - sending "'):
            self.assertIn(new, src)

    def test_technical_names_are_routefab(self):
        m = load_addin()
        self.assertEqual(os.path.basename(ADDIN), "RouteFab.py")
        self.assertEqual((m.ADDIN_NAME, m.PANEL_ID, m.CMD_SEND_ID, m.CMD_SETTINGS_ID, m.CMD_VAULT_ID, m.ATTR_GROUP),
                         ("RouteFab", "RouteFab_Panel", "RouteFab_SendToOdoo", "RouteFab_Settings", "RouteFab_Vault", "RouteFab"))
        self.assertEqual(m.SETTINGS_PATH, os.path.join(m.own_folder(os.environ.get("APPDATA", os.path.expanduser("~")), "RouteFab", "LaserCAM"), "fusion-settings.json"))

    def test_the_earlier_name_is_left_only_where_old_data_is_read(self):
        allowed = ("OLD_APP_NAME", "OLD_SEND_MODES", "_DPAPI_OLD_ENTROPY", "OLD_ATTR_GROUP", "kindiss/lasercam-cad-addins",
                   "x_studio_lasercam", "LaserCAM Connector module", '"LaserCAM Vault"')
        left = []
        for path in (ADDIN, os.path.join(os.path.dirname(ADDIN), "lcvault.py"), os.path.join(os.path.dirname(ADDIN), "RouteFab.manifest")):
            with open(path, encoding="utf-8") as f:
                for n, line in enumerate(f, 1):
                    if "lasercam" in line.lower() and not any(a in line for a in allowed):
                        left.append("%s:%d: %s" % (os.path.basename(path), n, line.strip()[:90]))
        self.assertEqual(left, [])


class EarlierVersion(unittest.TestCase):
    """A PC where a version before 1.17 (named LaserCAM) was used: its settings, keys and designs keep working."""

    def test_own_folder_is_routefab_unless_only_the_earlier_one_is_there(self):
        import shutil
        m = load_addin()
        root = tempfile.mkdtemp()
        try:
            self.assertEqual(m.own_folder(root, "RouteFab", "LaserCAM"), os.path.join(root, "RouteFab"))
            os.makedirs(os.path.join(root, "LaserCAM"))
            self.assertEqual(m.own_folder(root, "RouteFab", "LaserCAM"), os.path.join(root, "LaserCAM"), "not moved yet: the earlier one")
            os.makedirs(os.path.join(root, "RouteFab"))
            self.assertEqual(m.own_folder(root, "RouteFab", "LaserCAM"), os.path.join(root, "RouteFab"))
        finally:
            shutil.rmtree(root, ignore_errors=True)

    @unittest.skipUnless(os.name == "nt", "Windows DPAPI")
    def test_key_saved_by_an_earlier_version_is_read(self):
        import base64
        m = load_addin()
        old = m._DPAPI_PREFIX + base64.b64encode(m._dpapi(b"secret-1", True, b"LaserCAM-settings-v1")).decode("ascii")
        self.assertEqual(m.unprotect_secret(old), "secret-1")
        new = m.protect_secret("secret-2")
        self.assertEqual(m.unprotect_secret(new), "secret-2")
        raw = base64.b64decode(new[len(m._DPAPI_PREFIX):])
        self.assertIsNone(m._dpapi(raw, False, b"LaserCAM-settings-v1"), "a key saved now is protected under the new name")

    def test_design_opened_from_the_vault_by_an_earlier_version_is_recognised(self):
        m = load_addin()

        class Attrs(object):
            def __init__(self, groups):
                self.groups = groups

            def itemByName(self, group, name):
                v = self.groups.get(group, {}).get(name)
                return types.SimpleNamespace(value=v) if v is not None else None

        old = types.SimpleNamespace(attributes=Attrs({"LaserCAM": {"item": "101-PLATE"}}))
        self.assertEqual(m._attr(old, "item"), "101-PLATE")
        both = types.SimpleNamespace(attributes=Attrs({"LaserCAM": {"item": "OLD"}, "RouteFab": {"item": "NEW"}}))
        self.assertEqual(m._attr(both, "item"), "NEW")
        self.assertEqual(m._attr(types.SimpleNamespace(attributes=Attrs({})), "item"), "")


if __name__ == "__main__":
    unittest.main(verbosity=2)
