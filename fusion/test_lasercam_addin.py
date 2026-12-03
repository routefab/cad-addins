# -*- coding: utf-8 -*-
"""Tests of the Fusion add-in (fusion/LaserCAM/LaserCAM.py) without Fusion: `adsk` is replaced by empty modules,
the network (`http`), the windows (`msg` / `warn` / `err` / `ask_text`), the browser and the Fusion geometry are stand-ins.

Checked: the road WITHOUT Odoo (LaserCAM only) next to the road WITH Odoo.
Run (from LaserCAM/):  python fusion/test_lasercam_addin.py
"""
import importlib.util
import json
import os
import sys
import tempfile
import types
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ADDIN = os.path.join(HERE, "LaserCAM", "LaserCAM.py")


def _fake_adsk():
    adsk = types.ModuleType("adsk")
    core = types.ModuleType("adsk.core")
    fusion = types.ModuleType("adsk.fusion")
    for name in ("CommandEventHandler", "CommandCreatedEventHandler", "InputChangedEventHandler"):
        setattr(core, name, type(name, (object,), {}))
    adsk.core, adsk.fusion = core, fusion
    sys.modules["adsk"], sys.modules["adsk.core"], sys.modules["adsk.fusion"] = adsk, core, fusion


def load_addin():
    _fake_adsk()
    spec = importlib.util.spec_from_file_location("lasercam_addin_under_test", ADDIN)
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
        self.attributes = None
        self.job_status = job_status
        self.job_resp = job_resp
        self.latest = None         # the answer of /addins/version: (status, dict) or None = the server cannot be reached
        self.now = 1800000000.0    # controlled time (seconds)
        self.asked = []            # the questions of ask_yes_no
        self.answer = True         # what the user answers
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
            if url.endswith("/quote"):
                return 200, json.dumps({"parts": [{"netKgPerPart": 1.25, "usedKgPerPart": 1.6, "secPerPart": 42,
                                                    "pricePerPart": 3.1, "partsPerSheet": 12, "algo": "grid"}]})
            raise AssertionError("unexpected request: %s %s" % (method, url))
        m.http = http

        def odoo_call(s, model, method, kwargs):
            w.odoo_calls.append((model, method))
            return []
        m.odoo_call = odoo_call

        m.msg = lambda text, title="LaserCAM", icon=None: w.dialogs.append(("msg", text))
        m.warn = lambda text, title="LaserCAM": w.dialogs.append(("warn", text))
        m.err = lambda text, title="LaserCAM": w.dialogs.append(("err", text))

        def ask_yes_no(text, title="LaserCAM"):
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

        class Progress(object):
            def __init__(self, title):
                pass

            def __call__(self, pct, text):
                pass

            def hide(self):
                pass
        m._Progress = Progress

        def settings_cmd():
            w.settings_opened += 1
        m._ui = types.SimpleNamespace(
            commandDefinitions=types.SimpleNamespace(itemById=lambda cid: types.SimpleNamespace(execute=settings_cmd)),
            messageBox=lambda text, *a: w.dialogs.append(("crash", text)))

    def click_send(self):
        """The "Send" button: commandCreated, and when the window has no inputs Fusion calls execute at once."""
        cmd = self.cmd = Cmd()
        self.m.SendCreatedHandler().notify(types.SimpleNamespace(command=cmd))
        if not cmd.commandInputs.added:
            for h in cmd.execute.handlers:
                h.notify(types.SimpleNamespace(command=cmd))
        return self

    def confirm(self, action_name, mode_name="This is the product"):
        """In the "Send" window the action `action_name` is selected, nothing is picked in the list, OK is pressed."""
        radio = {"action": action_name, "mode": mode_name}

        def item(i):
            if i in radio:
                return types.SimpleNamespace(selectedItem=types.SimpleNamespace(name=radio[i]))
            if i == "products":
                return types.SimpleNamespace(selectedRow=-1)
            return types.SimpleNamespace(value=True)
        cmd = types.SimpleNamespace(commandInputs=types.SimpleNamespace(itemById=item))
        for h in self.cmd.execute.handlers:
            h.notify(types.SimpleNamespace(command=cmd))
        return self

    def posts(self, suffix):
        return [b for (meth, url, b) in self.http_calls if url.endswith(suffix)]

    def texts(self, kind):
        return [t for (k, t) in self.dialogs if k == kind]


LC = {"LC_PID": 7, "LC_KEY": "secret-key"}
ODOO = {"ODOO_URL": "https://x.odoo.com", "ODOO_API_KEY": "odoo-key"}


class WithoutOdoo(unittest.TestCase):
    def test_job_goes_to_lasercam_and_odoo_is_never_called(self):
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
        w = World(LC, job_status=403, job_resp=json.dumps({"error": "plan: sending to LaserCAM (nesting) needs the Basic plan"})).click_send()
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

    def test_half_filled_odoo_is_a_mistake_not_the_lasercam_only_path(self):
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
        self.assertEqual(w.http_calls, [], "nothing is sent to LaserCAM until the window is confirmed")

    def _dialog(self, extra=None):
        s = dict(LC)
        s.update(ODOO)
        s.update(extra or {})
        w = World(s).click_send()
        return w, w.cmd.commandInputs.radio["action"]

    def test_dialog_offers_lasercam_only_next_to_the_two_odoo_ways(self):
        w, actions = self._dialog()
        names = [n for (n, sel) in actions]
        self.assertEqual(len(names), 3)
        self.assertEqual(len([n for n in names if n.startswith("Send to RouteFab only")]), 1)
        self.assertEqual(len([n for n in names if n.startswith("Send to RouteFab and Odoo")]), 1)
        self.assertEqual(len([n for n in names if n.startswith("Send files")]), 1)
        self.assertEqual([sel for (n, sel) in actions].count(True), 1)

    def test_lasercam_only_choice_sends_the_job_and_leaves_odoo_alone(self):
        # The Odoo address and key are set, but the user chose "LaserCAM only" in the window: the product is neither searched nor created.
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
        self.assertEqual(w.saved["SEND_MODE"], "lasercam-only")

    def test_last_choice_lasercam_only_is_preselected_next_time(self):
        w, actions = self._dialog({"SEND_MODE": "lasercam-only"})
        self.assertEqual([n for (n, sel) in actions if sel][0][:21], "Send to RouteFab only")

    def test_lasercam_and_odoo_choice_still_needs_a_product_row(self):
        w, actions = self._dialog()
        both = [n for (n, sel) in actions if n.startswith("Send to RouteFab and Odoo")][0]
        w.confirm(both)
        self.assertIn("Select a product row", " ".join(w.texts("err")))
        self.assertEqual(w.posts("/job"), [])


class UpdateCheck(unittest.TestCase):
    """The add-in offers an update when the server knows a newer version. It asks only our server, at most once a day."""
    NEWER = (200, {"version": "99.0.0", "url": "https://github.com/kindiss/lasercam-cad-addins/releases/download/v99.0.0/LaserCAM-Setup-99.0.0.exe"})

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
        w = self.world((200, {"version": "0.0.1", "url": "https://github.com/kindiss/lasercam-cad-addins/releases/latest"}))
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
        self.assertEqual(w.opened[-1], "https://github.com/kindiss/lasercam-cad-addins/releases/latest")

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
            spec = importlib.util.spec_from_file_location("lasercam_addin_without_vault", os.path.join(folder, "LaserCAM.py"))
            mod = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(mod)
            self.assertFalse(mod.HAS_VAULT)
            self.assertTrue(issubclass(mod.lcvault.VaultError, Exception))
        finally:
            sys.path[:] = kept_path
            if kept_module is not None:
                sys.modules["lcvault"] = kept_module
        self.assertTrue(load_addin().HAS_VAULT)


class Naming(unittest.TestCase):
    """The add-in is shown as RouteFab; "LaserCAM" stays where it means the nesting program and in technical names."""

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
        for old in ("LaserCAM Settings", "LaserCAM failed", "LaserCAM is not", "LaserCAM add-in", '"Send to LaserCAM"',
                    "LaserCAM - sending", "LaserCAM -> Odoo", "Send to LaserCAM again"):
            self.assertNotIn(old, src)

    def test_technical_names_stay_lasercam(self):
        m = load_addin()
        self.assertEqual((m.PANEL_ID, m.CMD_SEND_ID, m.CMD_SETTINGS_ID, m.ATTR_GROUP),
                         ("LaserCAM_Panel", "LaserCAM_SendToOdoo", "LaserCAM_Settings", "LaserCAM"))
        self.assertIn(os.sep + "LaserCAM" + os.sep, m.SETTINGS_PATH)

    def test_no_window_text_names_lasercam(self):
        """Every text the user reads says RouteFab. What stays: the name of the Odoo App Store module and the working folder."""
        import ast
        with open(ADDIN, encoding="utf-8") as f:
            tree = ast.parse(f.read())
        docs = set()
        for node in ast.walk(tree):
            if isinstance(node, (ast.FunctionDef, ast.ClassDef, ast.Module)) and ast.get_docstring(node, clean=False):
                docs.add(node.body[0].value)
        left = []
        for node in ast.walk(tree):
            if isinstance(node, ast.Constant) and isinstance(node.value, str) and node not in docs and "LaserCAM" in node.value and " " in node.value:
                if "LaserCAM Connector module" in node.value or "LaserCAM Vault" in node.value:
                    continue
                left.append(node.value[:70])
        self.assertEqual(left, [])


if __name__ == "__main__":
    unittest.main(verbosity=2)
