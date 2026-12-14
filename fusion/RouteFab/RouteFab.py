# ============================================================================
#  UCASE RouteFab - "Send to RouteFab" (Autodesk Fusion add-in, Python)
#
#  One-to-one port of the SolidWorks VBA macro solidworks/ExportToOdoo.bas.
#  One click on the active sheet metal component:
#    1. Exports the flat pattern DXF to a temp file.
#    2. Reads thickness (sheet metal rule), material (body material) and the Odoo
#       number (component Part Number).
#    3. Odoo: finds the product by Internal Reference = number (creates it if missing),
#       reads the BOM sheet line ("T x W x H") for material / thickness / sheet size.
#    4. OPEN_APP = true: creates a RouteFab job and opens it in the browser; the user nests
#       there and clicks "Save to Odoo".
#       OPEN_APP = false: silent /api/quote, then weight + DXF + quote summary are written
#       to Odoo from here.
#
#  Without Odoo (ODOO_URL and ODOO_API_KEY both empty, LC_PID + LC_KEY set): step 3 is skipped -
#  thickness and material come from Fusion, the Part Number is optional, nothing touches Odoo.
#
#  Settings: %APPDATA%\RouteFab\fusion-settings.json (command "RouteFab Settings").
# ============================================================================
import adsk.core
import adsk.fusion
try:
    import adsk.drawing             # drawings -> PDF; where Fusion has no such interface the add-in works without it
except Exception:
    pass
import base64
import datetime
import json
import math
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
import traceback
import urllib.error
import urllib.request
import webbrowser

# The vault rules (ownership, working folder, check-in) live in a module of their own next to this file: pure Python,
# tested without Fusion.
_HERE = os.path.dirname(os.path.abspath(__file__))
if _HERE not in sys.path:
    sys.path.insert(0, _HERE)
# The vault is a part of the setup a person may leave out: without lcvault.py there is no vault button, no vault
# settings, and a send takes everything from Fusion.
try:
    import lcvault  # noqa: E402
    HAS_VAULT = True
except ImportError:
    class _NoVaultModule(object):
        class VaultError(Exception):
            pass
    lcvault = _NoVaultModule()
    HAS_VAULT = False

_app = None
_ui = None
_handlers = []          # keep handler references alive for the life of the add-in
_token = ""             # RouteFab session token (cached per Fusion session)

ADDIN_NAME = "RouteFab"
CMD_SEND_ID = "RouteFab_SendToOdoo"
CMD_SETTINGS_ID = "RouteFab_Settings"
CMD_VAULT_ID = "RouteFab_Vault"
ALL_CMD_IDS = (CMD_SEND_ID, CMD_VAULT_ID, CMD_SETTINGS_ID)
PANEL_ID = "RouteFab_Panel"
PANEL_NAME = "RouteFab"
WORKSPACE_ID = "FusionSolidEnvironment"
TAB_IDS = ["SolidTab", "SheetMetalTab"]
RESOURCES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "resources")

# ---------------- SETTINGS ----------------
APP_NAME, OLD_APP_NAME = "RouteFab", "LaserCAM"


def own_folder(root, name, old):
    """root/name, unless only the folder of a version before 1.17 (root/old) is there (not moved yet): then that one."""
    new_dir, old_dir = os.path.join(root, name), os.path.join(root, old)
    return old_dir if not os.path.isdir(new_dir) and os.path.isdir(old_dir) else new_dir


SETTINGS_PATH = os.path.join(own_folder(os.environ.get("APPDATA", os.path.expanduser("~")), APP_NAME, OLD_APP_NAME), "fusion-settings.json")
# ---- "a newer version is available" check (same rules as the SolidWorks add-in, UpdateCheck.cs) ----
# Version of the installer this file ships in. MUST match AppVersion in installer/RouteFab-Setup.iss
# (checked by scripts/addins-version-check.mjs).
SUITE_VERSION = "1.19.7"
UPDATE_STATE_PATH = os.path.join(os.path.dirname(SETTINGS_PATH), "update-check.json")
RELEASES_PAGE = "https://github.com/routefab/cad-addins/releases/latest"
# download links taken from the server's answer: only of this repository, under its address now or before it moved
OWN_URL_PREFIXES = ("https://github.com/routefab/cad-addins/releases/", "https://github.com/kindiss/lasercam-cad-addins/releases/")
DEFAULTS = {
    "LC_API": "https://laser.ucase.eu/api",
    "CHECK_UPDATES": True,        # ask the RouteFab server once a day whether a newer add-in version exists
    "LC_PID": 0,                  # Odoo contact id (res.partner) that holds the RouteFab plan
    "LC_KEY": "",                 # RouteFab key from that contact (x_studio_lasercam_key)
    "ODOO_URL": "",               # your Odoo address, e.g. https://mycompany.odoo.com
    "ODOO_API_KEY": "",           # Odoo user API key (My Profile -> Account Security -> New API Key)
    "ODOO_DB": "",                # empty = default database (Odoo Online)
    "NUMBER_PROPERTY": "Number",  # unused in Fusion: the Odoo number is the component Part Number
    "TEMPLATE_NUMBER": "",        # product whose BOM sheet line is used when the part's product has no BOM yet
    "USE_ODOO_SHEET": True,       # material / thickness / sheet from the Odoo BOM sheet line
    "DEFAULT_GAS": "O2",          # O2 / N2 / air
    "SHEET_W": 1250.0,
    "SHEET_H": 2500.0,
    "SHEET_MARGIN": 5.0,
    "SPACING": 5.0,
    "PRICE_PER_KG": 0.9,
    "QUANTITY": 1,
    "SEND_MODE": "routefab",      # last choice in the Send dialog: routefab-only | routefab | odoo (files straight to the product)
    "ATTACH_DXF": True,           # Send dialog defaults (direct send): DXF flat pattern
    "ATTACH_STEP": True,          # STEP export
    "ATTACH_CAD": True,           # Fusion archive (.f3d)
    "OPEN_APP": True,             # true: open RouteFab in the browser; false: silent /api/quote + write to Odoo from here
    "SEND_ODOO_FROM_APP": True,   # true: RouteFab's "Save to Odoo" writes to Odoo directly (credentials travel with the job)
    "PDM_VAULT": "",              # folder of the shared vault (the "Vault" button: open, take ownership, check in); empty = none
    "PDM_WORKDIR": "",            # where the copies of files opened from the vault are kept; empty = Documents\RouteFab Vault
    "EXPORT_STEP": True,          # sending an assembly: STEP of every made part and of the assemblies travels to RouteFab
}
SECRET_KEYS = ("LC_KEY", "ODOO_API_KEY")


# ---- secrets at rest: Windows DPAPI (current user) via ctypes; "dpapi:<base64>" in the JSON ----
# the same choices as versions before 1.17 stored them
OLD_SEND_MODES = {"lasercam": "routefab", "lasercam-only": "routefab-only"}

_SECRET_KEYS = ("LC_KEY", "ODOO_API_KEY")
_DPAPI_PREFIX = "dpapi:"
_DPAPI_ENTROPY = b"RouteFab-settings-v1"
_DPAPI_OLD_ENTROPY = b"LaserCAM-settings-v1"   # keys saved by versions before 1.17: still read, saved under the new one


def _dpapi(data, protect, entropy=_DPAPI_ENTROPY):
    """CryptProtectData / CryptUnprotectData (Windows only). Returns bytes or None."""
    import ctypes
    import ctypes.wintypes as wt
    if os.name != "nt":
        return None

    class BLOB(ctypes.Structure):
        _fields_ = [("cbData", wt.DWORD), ("pbData", ctypes.POINTER(ctypes.c_char))]

    def blob(b):
        buf = ctypes.create_string_buffer(b, len(b))
        return BLOB(len(b), ctypes.cast(buf, ctypes.POINTER(ctypes.c_char))), buf
    inp, _keep1 = blob(data)
    ent, _keep2 = blob(entropy)
    out = BLOB()
    fn = ctypes.windll.crypt32.CryptProtectData if protect else ctypes.windll.crypt32.CryptUnprotectData
    ok = fn(ctypes.byref(inp), None, ctypes.byref(ent), None, None, 0, ctypes.byref(out))
    if not ok:
        return None
    try:
        return ctypes.string_at(out.pbData, out.cbData)
    finally:
        ctypes.windll.kernel32.LocalFree(out.pbData)


def protect_secret(plain):
    if not plain:
        return ""
    raw = _dpapi(plain.encode("utf-8"), True)
    return (_DPAPI_PREFIX + base64.b64encode(raw).decode("ascii")) if raw else plain


def unprotect_secret(stored):
    if not stored or not str(stored).startswith(_DPAPI_PREFIX):
        return stored or ""
    data = base64.b64decode(stored[len(_DPAPI_PREFIX):])
    for entropy in (_DPAPI_ENTROPY, _DPAPI_OLD_ENTROPY):
        raw = _dpapi(data, False, entropy)
        if raw:
            return raw.decode("utf-8")
    return ""   # other user / PC -> empty, the dialog asks again


def load_settings():
    """Read the settings JSON; create it with defaults on first run. Unknown keys are kept."""
    s = dict(DEFAULTS)
    try:
        if os.path.isfile(SETTINGS_PATH):
            with open(SETTINGS_PATH, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict):
                s.update(data)
                had_plain = False
                for k in _SECRET_KEYS:
                    v = s.get(k) or ""
                    if v and not str(v).startswith(_DPAPI_PREFIX):
                        had_plain = True
                    s[k] = unprotect_secret(v)
                if had_plain:
                    try:
                        save_settings(s)   # upgrade: encrypt the old plain-text keys
                    except Exception:
                        pass
        else:
            save_settings(s)
    except Exception:
        pass
    return s


def save_settings(s):
    os.makedirs(os.path.dirname(SETTINGS_PATH), exist_ok=True)
    out = dict(s)
    for k in _SECRET_KEYS:
        out[k] = protect_secret(str(s.get(k) or ""))
    with open(SETTINGS_PATH, "w", encoding="utf-8") as f:
        json.dump(out, f, indent=2)


def mask(secret):
    """Never show a key in full: only the last 4 characters."""
    secret = str(secret or "")
    if not secret:
        return "(not set)"
    return "****" + secret[-4:] if len(secret) > 4 else "****"


# ---------------- helpers ----------------
def num_str(d):
    """Like VBA NumStr: 3.0 -> '3', 2.5 -> '2.5'."""
    try:
        d = float(d)
    except Exception:
        return str(d)
    if d == int(d):
        return str(int(d))
    return repr(round(d, 6)).rstrip("0").rstrip(".")


def safe_name(s):
    return re.sub(r"[^A-Za-z0-9_.-]", "_", s)


def clean_title(t):
    """Component name without a file extension, the Fusion " vN" version suffix and surrounding spaces."""
    t = re.sub(r"\.(sldprt|sldasm|slddrw|f3d|step|stp|iges|igs|x_t|sat)$", "", t.strip(), flags=re.IGNORECASE).strip()
    return re.sub(r"\s+v\d+$", "", t, flags=re.IGNORECASE).strip()


def to_float(v, default=0.0):
    try:
        return float(str(v).replace(",", "."))
    except Exception:
        return default


def to_int(v, default=0):
    try:
        return int(float(str(v).replace(",", ".")))
    except Exception:
        return default


def msg(text, title="RouteFab", icon=None):
    if icon is None:
        icon = adsk.core.MessageBoxIconTypes.InformationIconType
    _ui.messageBox(text, title, adsk.core.MessageBoxButtonTypes.OKButtonType, icon)


def warn(text, title="RouteFab"):
    msg(text, title, adsk.core.MessageBoxIconTypes.WarningIconType)


def err(text, title="RouteFab"):
    msg(text, title, adsk.core.MessageBoxIconTypes.CriticalIconType)


def ask_yes_no(text, title="RouteFab"):
    r = _ui.messageBox(text, title, adsk.core.MessageBoxButtonTypes.YesNoButtonType,
                       adsk.core.MessageBoxIconTypes.QuestionIconType)
    return r == adsk.core.DialogResults.DialogYes


def ask_text(prompt, default=""):
    """inputBox returns (text, cancelled). Empty string when cancelled."""
    result, cancelled = _ui.inputBox(prompt, "RouteFab", default)
    if cancelled:
        return ""
    return (result or "").strip()


# ---------------- HTTP ----------------
def http(method, url, body=None, headers=None, timeout=600):
    """Returns (status, text). Never raises on HTTP errors; raises on network errors."""
    data = None
    # Cloudflare in front of laser.ucase.eu answers 403 to the default "Python-urllib" agent.
    hdrs = {"Content-Type": "application/json", "User-Agent": "RouteFab-Fusion/1.0", "Accept": "application/json"}
    if headers:
        hdrs.update(headers)
    if body is not None:
        data = json.dumps(body).encode("utf-8")
    req = urllib.request.Request(url, data=data, headers=hdrs, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return resp.status, resp.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        try:
            text = e.read().decode("utf-8", "replace")
        except Exception:
            text = ""
        return e.code, text
    except (urllib.error.URLError, OSError) as e:
        # no connection / wrong host / timeout -> status 0, the callers turn it into a plain-language message
        return 0, str(getattr(e, "reason", e))


# ---------------- newer version check ----------------
# The add-in asks only the RouteFab server (GET <LC_API>/addins/version), at most once a day and on a background
# thread. The request carries no data about the user, the PC or the files. The answer is kept in
# update-check.json next to the settings; the offer is shown from that file at the end of a command.
_VERSION_RE = re.compile(r"^\d+(\.\d+){1,3}$")


def _now():
    return time.time()


def _run_in_background(fn):
    threading.Thread(target=fn, daemon=True).start()


def version_cmp(a, b):
    """> 0 when a is newer than b. Compared number by number ("1.3.11" is newer than "1.3.9")."""
    pa = [int(x) if x.isdigit() else 0 for x in str(a).split(".")]
    pb = [int(x) if x.isdigit() else 0 for x in str(b).split(".")]
    for i in range(max(len(pa), len(pb))):
        d = (pa[i] if i < len(pa) else 0) - (pb[i] if i < len(pb) else 0)
        if d:
            return d
    return 0


def _update_state():
    try:
        with open(UPDATE_STATE_PATH, "r", encoding="utf-8") as f:
            d = json.load(f)
        return d if isinstance(d, dict) else {}
    except Exception:
        return {}


def _save_update_state(st):
    try:
        os.makedirs(os.path.dirname(UPDATE_STATE_PATH), exist_ok=True)
        with open(UPDATE_STATE_PATH, "w", encoding="utf-8") as f:
            json.dump(st, f)
    except Exception:
        pass


def known_update():
    """(version, url) of a newer version known from the last check, or None. Reads the state file only."""
    st = _update_state()
    latest = str(st.get("latest") or "")
    if not _VERSION_RE.match(latest) or version_cmp(latest, SUITE_VERSION) <= 0:
        return None
    url = str(st.get("url") or "")
    return latest, (url if url.startswith(OWN_URL_PREFIXES) else RELEASES_PAGE)


def refresh_update(s):
    """Asks the server in the background when the last check is older than a day. Never raises."""
    st = _update_state()
    try:
        if _now() - float(st.get("checkedAt") or 0) < 24 * 3600:
            return
    except Exception:
        pass
    api = str((s or {}).get("LC_API") or DEFAULTS["LC_API"]).rstrip("/")

    def work():
        try:
            status, text = http("GET", api + "/addins/version", timeout=5)
            if not status:
                return                      # offline: try again at the next command
            st2 = _update_state()
            st2["checkedAt"] = _now()       # the server answered (even an old one without this address): ask again tomorrow
            if status == 200:
                d = json.loads(text)
                v = d.get("version") if isinstance(d, dict) else None
                if isinstance(v, str) and _VERSION_RE.match(v):
                    st2["latest"] = v
                    st2["url"] = str(d.get("url") or "")
            _save_update_state(st2)
        except Exception:
            pass
    _run_in_background(work)


def offer_update():
    """Asks once per version per week whether to download the newer installer. True when the question was shown."""
    k = known_update()
    if not k:
        return False
    st = _update_state()
    try:
        if st.get("declined") == k[0] and _now() - float(st.get("declinedAt") or 0) < 7 * 86400:
            return False
    except Exception:
        pass
    if ask_yes_no("A newer version of UCASE RouteFab is available: %s (you have %s).\n\n"
                  "Download the installer now? Close Fusion and SolidWorks before you run it; your settings are kept."
                  % (k[0], SUITE_VERSION)):
        webbrowser.open(k[1])
    else:
        st["declined"] = k[0]
        st["declinedAt"] = _now()
        _save_update_state(st)
    return True


def after_command(s):
    """End of a command: offer a known newer version, then let the daily check run in the background."""
    try:
        if not (s or {}).get("CHECK_UPDATES", True):
            return                          # switched off in Settings
        offer_update()
        refresh_update(s)
    except Exception:
        pass


# ---------------- RouteFab ----------------
def ensure_token(s):
    global _token
    if _token:
        return True
    pid = to_int(s.get("LC_PID"))
    key = str(s.get("LC_KEY") or "")
    if not key or pid <= 0:
        warn("Sending to RouteFab (nesting, weight, time) needs your RouteFab key: RouteFab Settings -> LC_PID and LC_KEY (Basic plan, laser.ucase.eu). Sending files straight to the Odoo product works without it.")
        return False
    status, resp = http("POST", s["LC_API"] + "/session", {"pid": pid, "key": key}, timeout=60)
    if status != 200:
        err("RouteFab session failed (%s): check LC_PID / LC_KEY and the plan." % status)
        return False
    try:
        _token = json.loads(resp).get("token") or ""
    except Exception:
        _token = ""
    return bool(_token)


def lc_post(s, path, body):
    """POST to RouteFab with the bearer token; on 401 re-create the session once. Returns (status, text)."""
    global _token
    if not ensure_token(s):
        return None, ""
    status, resp = http("POST", s["LC_API"] + path, body, {"Authorization": "Bearer " + _token})
    if status == 401:
        _token = ""
        if ensure_token(s):
            status, resp = http("POST", s["LC_API"] + path, body, {"Authorization": "Bearer " + _token})
    return status, resp


# ---------------- Odoo (JSON-2 API, Odoo 17+/Online; bearer API key) ----------------
def odoo_http_message(s, status, resp, what):
    """Plain-language text for a failed Odoo request (shown to the user instead of the raw HTTP status)."""
    url = str(s.get("ODOO_URL") or "")
    if status == 0:
        return ("Cannot reach Odoo at %s (%s).\n\nCheck ODOO_URL in RouteFab Settings (e.g. https://company.odoo.com), "
                "the internet connection and VPN." % (url or "(ODOO_URL is empty)", resp[:120]))
    if status in (401, 403):
        if not str(s.get("ODOO_API_KEY") or "").strip():
            return ("Odoo rejected the request because the API key is empty (HTTP %s).\n\nRouteFab Settings -> ODOO_API_KEY: "
                    "in Odoo open My profile > Account security > New API key, copy the key and paste it there. "
                    "Keys are stored encrypted and cannot be viewed again - if lost, create a new one." % status)
        return ("Odoo rejected the API key (HTTP %s).\n\nThe key in RouteFab Settings is wrong, revoked or belongs to another Odoo. "
                "Create a new key in Odoo (My profile > Account security > New API key) and paste it into ODOO_API_KEY. "
                "On-premise Odoo with several databases also needs ODOO_DB." % status)
    if status == 404:
        return ("Odoo did not answer at %s (HTTP 404, %s).\n\nCheck ODOO_URL in RouteFab Settings. This direct connection needs Odoo 19 or newer; "
                "for older Odoo use the LaserCAM Connector module (Odoo App Store)." % (url, what))
    if status >= 500:
        return "Odoo server error (HTTP %s) on %s:\n%s" % (status, what, resp[:300])
    return "Odoo %s -> HTTP %s: %s" % (what, status, resp[:300])


def odoo_blank(s):
    """No Odoo address and no Odoo API key: the user works with RouteFab only (no Odoo)."""
    return not str(s.get("ODOO_URL") or "").strip() and not str(s.get("ODOO_API_KEY") or "").strip()


def routefab_key_set(s):
    return bool(str(s.get("LC_KEY") or "")) and to_int(s.get("LC_PID")) > 0


def open_settings():
    try:
        cd = _ui.commandDefinitions.itemById(CMD_SETTINGS_ID)
        if cd:
            cd.execute()
    except Exception:
        pass


def not_set_up():
    """First run with nothing filled in: both ways to use the add-in, then RouteFab Settings."""
    warn("RouteFab is not set up yet. Fill in RouteFab Settings one of two ways:\n\n"
         "1. RouteFab only (no Odoo): LC_PID and LC_KEY - your RouteFab key from laser.ucase.eu (Basic plan). "
         "The flat pattern opens in RouteFab for nesting.\n\n"
         "2. With Odoo: ODOO_URL and ODOO_API_KEY (in Odoo: My profile > Account security > New API key). "
         "Add LC_PID and LC_KEY too if you want nesting, weight and time in RouteFab.\n\n"
         "The Settings dialog opens now.")
    open_settings()


def odoo_ready(s):
    """First-run guard: without the Odoo address or API key every request would fail with a bare 401 -
    explain what is missing and open RouteFab Settings instead."""
    url = str(s.get("ODOO_URL") or "").strip()
    key = str(s.get("ODOO_API_KEY") or "").strip()
    if url and key:
        return True
    missing = [name for name, ok in (("the Odoo address (ODOO_URL)", bool(url)), ("the Odoo API key (ODOO_API_KEY)", bool(key))) if not ok]
    warn("RouteFab is not connected to Odoo yet - %s %s missing.\n\n"
         "Fill in RouteFab Settings:\n"
         "- ODOO_URL: your Odoo address, e.g. https://company.odoo.com\n"
         "- ODOO_API_KEY: in Odoo open My profile > Account security > New API key, copy it once and paste it here "
         "(keys are stored encrypted and cannot be viewed again)\n"
         "- ODOO_DB: only for on-premise Odoo with several databases\n\n"
         "The Settings dialog opens now." % (" and ".join(missing), "are" if len(missing) > 1 else "is"))
    open_settings()
    return False


def odoo_call(s, model, method, kwargs):
    headers = {"Authorization": "bearer " + str(s.get("ODOO_API_KEY") or "")}
    if s.get("ODOO_DB"):
        headers["X-Odoo-Database"] = s["ODOO_DB"]
    url = s["ODOO_URL"].rstrip("/") + "/json/2/" + model + "/" + method
    status, resp = http("POST", url, kwargs, headers, timeout=120)
    if status < 200 or status >= 300:
        raise RuntimeError(odoo_http_message(s, status, resp, "%s.%s" % (model, method)))
    try:
        return json.loads(resp)
    except Exception:
        return resp


def first_id(rows):
    if isinstance(rows, list) and rows and isinstance(rows[0], dict):
        return to_int(rows[0].get("id"))
    return 0


def odoo_find_product(s, code):
    r = odoo_call(s, "product.product", "search_read",
                  {"domain": [["default_code", "=", code]], "fields": ["id"], "limit": 1})
    pid = first_id(r)
    if pid == 0:
        # fallback: product name starts with the number
        r = odoo_call(s, "product.product", "search_read",
                      {"domain": [["name", "=ilike", code + "%"]], "fields": ["id"], "limit": 1})
        pid = first_id(r)
    return pid


def odoo_template_of(s, pid):
    """product.template id for a product.product id (attachments + Studio fields live there)."""
    r = odoo_call(s, "product.product", "search_read",
                  {"domain": [["id", "=", pid]], "fields": ["product_tmpl_id"], "limit": 1})
    if isinstance(r, list) and r:
        v = r[0].get("product_tmpl_id")
        if isinstance(v, list) and v:
            return to_int(v[0])
        return to_int(v)
    return 0


SHEET_RE = re.compile(r"(\d+(?:[.,]\d+)?)\s*[xX*]\s*(\d+(?:[.,]\d+)?)\s*[xX*]\s*(\d+(?:[.,]\d+)?)")


def parse_sheet(text):
    """'DC01 3x1250x2500' -> dict(name, thick, w, h) or None. Thickness = smallest of the three."""
    m = SHEET_RE.search(text or "")
    if not m:
        return None
    a, b, c = (to_float(m.group(i)) for i in (1, 2, 3))
    t = min(a, b, c)
    if t <= 0 or t > 100:
        return None
    if t == a:
        d1, d2 = b, c
    elif t == b:
        d1, d2 = a, c
    else:
        d1, d2 = a, b
    return {"name": text, "thick": t, "w": min(d1, d2), "h": max(d1, d2)}


def odoo_sheet_of(s, tmpl_id):
    """BOM of a product template -> first component whose display name looks like 'T x W x H'.
    NOTE: ids go unquoted in the domain - a quoted id on a many2one field makes Odoo search by NAME."""
    if not tmpl_id:
        return None
    r = odoo_call(s, "mrp.bom", "search_read",
                  {"domain": [["product_tmpl_id", "=", int(tmpl_id)]], "fields": ["bom_line_ids"], "limit": 1})
    if not (isinstance(r, list) and r):
        return None
    ids = r[0].get("bom_line_ids") or []
    if not ids:
        return None
    lines = odoo_call(s, "mrp.bom.line", "search_read",
                      {"domain": [["id", "in", [int(i) for i in ids]]], "fields": ["product_id"]})
    for line in lines if isinstance(lines, list) else []:
        p = line.get("product_id")
        if isinstance(p, list) and len(p) >= 2:
            sheet = parse_sheet(str(p[1]))
            if sheet:
                sheet["productId"] = to_int(p[0])
                return sheet
    return None


def odoo_create_product(s, code, title):
    """Product name: the title if it already starts with the number, otherwise 'number title'."""
    if title.lower().startswith(code.lower()):
        nm = title
    else:
        nm = (code + " " + title).strip()
    r = odoo_call(s, "product.product", "create",
                  {"vals_list": [{"name": nm, "default_code": code, "type": "consu"}]})
    if isinstance(r, list) and r:
        return to_int(r[0])
    return to_int(r)


def odoo_write(s, model, rec_id, vals):
    odoo_call(s, model, "write", {"ids": [int(rec_id)], "vals": vals})


def odoo_attach(s, model, rec_id, file_name, path, mimetype="application/dxf"):
    """Attach a file to an Odoo record; an attachment with the same name is replaced (no duplicates)."""
    with open(path, "rb") as f:
        b64 = base64.b64encode(f.read()).decode("ascii")
    old = odoo_call(s, "ir.attachment", "search_read", {
        "domain": [["res_model", "=", model], ["res_id", "=", int(rec_id)], ["name", "=", file_name]],
        "fields": ["id"], "limit": 1})
    if old:
        odoo_call(s, "ir.attachment", "write", {"ids": [int(old[0]["id"])], "vals": {"datas": b64}})
        return
    odoo_call(s, "ir.attachment", "create", {"vals_list": [{
        "name": file_name, "res_model": model, "res_id": int(rec_id),
        "type": "binary", "datas": b64, "mimetype": mimetype}]})


def upload_attachments(s, design, comp, body, tmpl, number, progress, with_dxf, with_step, with_cad):
    """Ticked files (DXF flat pattern, STEP, .f3d) -> Odoo product attachments. Returns a summary string."""
    if not tmpl:
        return ""
    files = []
    stem = safe_name(number)
    em = design.exportManager
    if with_dxf:
        progress(40, "Exporting the flat pattern DXF...")
        path = os.path.join(tempfile.gettempdir(), "routefab_" + stem + ".dxf")
        try:
            fp = ensure_flat_pattern(comp, body)
            if export_flat_dxf(design, fp, path):
                files.append((stem + ".dxf", path, "application/dxf"))
        except Exception as e:
            files.append((stem + ".dxf", None, str(e)))
    if with_cad:
        progress(72, "Exporting the Fusion archive (.f3d)...")
        path = os.path.join(tempfile.gettempdir(), "routefab_" + stem + ".f3d")
        try:
            if os.path.isfile(path):
                os.remove(path)
            opts = em.createFusionArchiveExportOptions(path)
            if em.execute(opts) and os.path.isfile(path):
                files.append((stem + ".f3d", path, "application/octet-stream"))
        except Exception as e:
            files.append((stem + ".f3d", None, str(e)))
    if with_step:
        progress(78, "Exporting STEP...")
        path = os.path.join(tempfile.gettempdir(), "routefab_" + stem + ".step")
        try:
            if os.path.isfile(path):
                os.remove(path)
            opts = em.createSTEPExportOptions(path, comp)
            if em.execute(opts) and os.path.isfile(path):
                files.append((stem + ".step", path, "application/step"))
        except Exception as e:
            files.append((stem + ".step", None, str(e)))
    done = []
    n = len([f for f in files if f[1]])
    i = 0
    for name, path, mime in files:
        if not path:
            done.append("%s FAILED: %s" % (name, mime))
            continue
        i += 1
        progress(80 + int(18.0 * i / max(n, 1)), "Uploading to Odoo (%d/%d): %s..." % (i, n, name))
        try:
            odoo_attach(s, "product.template", tmpl, name, path, mime)
            done.append("%s (%d KB)" % (name, os.path.getsize(path) // 1024))
        except Exception as e:
            done.append("%s FAILED: %s" % (name, e))
    return ", ".join(done)


# ---------------- Fusion ----------------
def get_design():
    design = adsk.fusion.Design.cast(_app.activeProduct)
    if not design:
        err("Open a sheet metal design first.")
    return design


def sheet_metal_body(comp):
    for i in range(comp.bRepBodies.count):
        body = comp.bRepBodies.item(i)
        try:
            if body.isSheetMetal:
                return body
        except Exception:
            pass
    return None


def find_sheet_metal(design, allow_solid=False):
    """(component, sheet metal body) to export, or (None, None) with an error shown.
    Order: selected body -> selected occurrence's component -> root component -> the ONLY
    component in the design that has a sheet metal body (parts are often nested in a sub-component).
    allow_solid: the part is sent to RouteFab as a product of one part, where its STEP goes with it - so a part
    without a sheet metal body (opened from the vault, imported: a plain solid) is taken too, as (component, None);
    one RouteFab takes for a sheet part is converted to sheet metal on the way (convert_plain_sheets), any other goes
    with its STEP and without a flat pattern. The roads that need the flat pattern do not allow it."""
    sel = _ui.activeSelections
    if sel.count == 1:
        ent = sel.item(0).entity
        body = adsk.fusion.BRepBody.cast(ent)
        if body:
            try:
                if body.isSheetMetal:
                    return body.parentComponent, body
            except Exception:
                pass
            if allow_solid:
                return body.parentComponent, None
            err("The selected body is not sheet metal. Convert it first (Sheet Metal -> Convert to Sheet Metal).")
            return None, None
        occ = adsk.fusion.Occurrence.cast(ent)
        if occ:
            b = sheet_metal_body(occ.component)
            if b:
                return occ.component, b
            if allow_solid:
                return occ.component, None
            err("No sheet metal body in the selected component \"%s\"." % occ.component.name)
            return None, None
    root = design.rootComponent
    b = sheet_metal_body(root)
    if b:
        return root, b
    found = []
    try:
        comps = design.allComponents
        for i in range(comps.count):
            c = comps.item(i)
            if c == root:
                continue
            b = sheet_metal_body(c)
            if b:
                found.append((c, b))
    except Exception:
        pass
    if len(found) == 1:
        return found[0]
    if len(found) > 1:
        err("Several components have sheet metal bodies: %s. Select the body (or the component) to send, then click Send to RouteFab again." % ", ".join(c.name for c, _ in found))
        return None, None
    nbodies = root.bRepBodies.count
    if allow_solid:
        if nbodies > 0:
            return root, None
        solid = []
        try:
            comps = design.allComponents
            solid = [c for c in (comps.item(i) for i in range(comps.count)) if c != root and c.bRepBodies.count > 0]
        except Exception:
            pass
        if len(solid) == 1:                         # a document that wraps the part in one component (an opened STEP)
            return solid[0], None
        if len(solid) > 1:
            err("Several components have bodies: %s. Select the one to send, then click Send to RouteFab again." % ", ".join(c.name for c in solid[:8]))
        else:
            err("There is no solid body in \"%s\" to send." % root.name)
        return None, None
    err("No sheet metal body found in \"%s\" (%d solid bodies). The part must be a Fusion sheet metal body: select the body, Sheet Metal -> Convert to Sheet Metal (imported SolidWorks / STEP bodies are plain solids), then click Send to RouteFab again." % (root.name, nbodies))
    return None, None


def sheet_thickness_mm(comp, flat_pattern):
    """Sheet metal rule thickness (cm -> mm); fallback: measured on the flat pattern body. 0 = unknown."""
    try:
        rule = comp.activeSheetMetalRule
        if rule and rule.thickness:
            v = rule.thickness.value * 10.0
            if v > 0:
                return round(v, 3)
    except Exception:
        pass
    try:
        if flat_pattern:
            body = flat_pattern.flatBody
            res = body.findThicknessAtFace(flat_pattern.topFace)   # preview API: returns (ok, thickness_cm)
            if isinstance(res, (list, tuple)) and len(res) >= 2 and res[0]:
                return round(float(res[1]) * 10.0, 3)
    except Exception:
        pass
    return 0.0


def body_material_name(body):
    try:
        if body and body.material:
            return body.material.name or ""
    except Exception:
        pass
    return ""


def largest_planar_face(body):
    best, best_area = None, -1.0
    for i in range(body.faces.count):
        face = body.faces.item(i)
        try:
            if face.geometry.surfaceType == adsk.core.SurfaceTypes.PlaneSurfaceType and face.area > best_area:
                best, best_area = face, face.area
        except Exception:
            pass
    return best


def ensure_flat_pattern(comp, body):
    fp = comp.flatPattern
    if fp:
        return fp
    face = largest_planar_face(body)
    if not face:
        raise RuntimeError("No planar face found on the sheet metal body to create the flat pattern.")
    fp = comp.createFlatPattern(face)
    if not fp:
        raise RuntimeError("createFlatPattern failed.")
    return fp


def export_flat_dxf(design, flat_pattern, path):
    """Flat pattern -> DXF (geometry only, mm), via ExportManager.createDXFFlatPatternExportOptions."""
    try:
        if os.path.isfile(path):
            os.remove(path)
    except Exception:
        pass
    em = design.exportManager
    opts = em.createDXFFlatPatternExportOptions(path, flat_pattern)
    if not opts:
        raise RuntimeError("createDXFFlatPatternExportOptions returned null.")
    try:
        opts.units = adsk.fusion.DistanceUnits.MillimeterDistanceUnits
        opts.isCenterLinesExported = False
        opts.isExtentLinesExported = False
    except Exception:
        pass
    ok = em.execute(opts)
    return bool(ok) and os.path.isfile(path)


def set_attributes(comp, values):
    """Results back into the component as attributes (group 'RouteFab'); best effort."""
    try:
        for k, v in values.items():
            comp.attributes.add("RouteFab", k, str(v))
    except Exception:
        pass


# ---------------- main flow (= VBA Main) ----------------
class _Progress(object):
    """Fusion progress dialog wrapper: the user sees each step instead of waiting for the browser."""
    def __init__(self, title):
        self.dlg = None
        try:
            self.dlg = _ui.createProgressDialog()
            self.dlg.isCancelButtonShown = False
            self.dlg.show("RouteFab - sending " + title, "Starting...", 0, 100, 0)
        except Exception:
            self.dlg = None

    def __call__(self, percent, text):
        if not self.dlg:
            return
        try:
            self.dlg.message = text
            self.dlg.progressValue = max(0, min(100, int(percent)))
            adsk.doEvents()
        except Exception:
            pass

    def hide(self):
        if self.dlg:
            try:
                self.dlg.hide()
            except Exception:
                pass


def component_number(comp):
    """Odoo number = component Part Number. Fusion defaults it to the component name, and an unsaved document
    gets a date/time stamp - both count as "not set": ask, suggesting the component NAME (never the stamp)."""
    number = (comp.partNumber or "").strip()
    stamp = re.match(r"^\d{4}-\d{2}-\d{2}", number) is not None
    if not number or number == comp.name or stamp:
        default = clean_title(comp.name) if (stamp or not number) else number
        if re.match(r"^\d{4}-\d{2}-\d{2}", default):
            default = ""
        number = ask_text("The component Part Number is not set. Enter the Odoo number (Internal Reference):", default)
        if not number:
            return ""
        comp.partNumber = number
    return number


def part_label(comp):
    """Part id for RouteFab without Odoo: the Part Number when it is really set, else the component name.
    Never asks and never changes the component (the number is not needed without Odoo)."""
    stamp = r"^\d{4}-\d{2}-\d{2}"
    number = (comp.partNumber or "").strip()
    if number and number != comp.name and not re.match(stamp, number):
        return number
    name = clean_title(comp.name or "")
    return name if name and not re.match(stamp, name) else "part"


def part_goes_as_product(s):
    """True when a single part is sent to RouteFab as a product of one part (the browser opens there). Then the part
    need not be Fusion sheet metal: its STEP goes with it, and without a sheet metal body it has no flat pattern."""
    return bool(s.get("OPEN_APP")) and routefab_key_set(s)


def send_to_odoo(pick=None, pending=None):
    """pick: None (find by number / create) or {"mode": product|template|new, "pid", "tmpl", "code"} from the picker.
    pending["odoo"] is False on the RouteFab-only path (no Odoo settings, or "RouteFab only" chosen in the Send
    dialog): nothing is read from or written to Odoo."""
    use_odoo = True
    if pending:
        s, design, comp, body, title, number = pending["s"], pending["design"], pending["comp"], pending["body"], pending["title"], pending["number"]
        use_odoo = pending.get("odoo", True)
    else:
        s = load_settings()
        design = get_design()
        if not design:
            return
        comp, body = find_sheet_metal(design, allow_solid=part_goes_as_product(s))
        if not comp:
            return
        title = clean_title(comp.name)
        number = component_number(comp)
        if not number:
            return
    if not (pick and pick.get("action") == "odoo") and s.get("OPEN_APP") and routefab_key_set(s):
        # One road, the same as in the SolidWorks add-in: a single part is the
        # product and its only part - the same data (threads, countersinks), drawing and STEP as with a whole
        # assembly, and the product is set up and created in Odoo from RouteFab, not from here.
        if pick and pick.get("mode") in ("product", "template"):
            log("part send: the product row picked in the Send dialog (%s) is not used - RouteFab finds the Odoo product by the number"
                % (pick.get("code") or pick.get("pid")))
        send_assembly(s, design, use_odoo, comp)
        return
    progress = _Progress(title)
    try:
        if pick and pick.get("action") == "odoo" and body is None:
            # the flat pattern of a direct send is made here, in Fusion: that takes a sheet metal body
            err("Sending files straight to the Odoo product needs a Fusion sheet metal body in \"%s\" (the flat pattern is made from it). "
                "Convert the body (Sheet Metal -> Convert to Sheet Metal), or choose \"Send to RouteFab\"." % title)
        elif pick and pick.get("action") == "odoo":
            _direct_send(s, design, comp, body, title, number, progress, pick)
        else:
            _send_steps(s, design, comp, body, title, number, progress, pick, use_odoo)
    finally:
        progress.hide()
    after_command(s)


def _resolve_product(s, comp, title, number, pick):
    """Odoo product from the picker result: (pid, tmpl, number, created, template_tmpl)."""
    created = False
    template_tmpl = 0
    tmpl = 0
    if pick:
        pid = int(pick.get("pid") or 0) if pick.get("mode") == "product" else odoo_find_product(s, number)
        if pick.get("mode") == "product":
            tmpl = int(pick.get("tmpl") or 0)
            code = (pick.get("code") or "").strip()
            if code and code != number:
                # The add-in never changes the Part Number by itself - it only says that the number
                # differs. This sending goes to the picked product; the component stays as it is.
                warn('The Part Number of this component is "%s", but the chosen Odoo product has the reference "%s".\n\n'
                     'The Part Number was NOT changed. This sending goes to the chosen product.\n'
                     'If the number in the component is wrong, correct it in Fusion yourself.' % (number, code))
                number = code
        elif pick.get("mode") == "template":
            template_tmpl = int(pick.get("tmpl") or 0)
        if pid == 0:
            pid = odoo_create_product(s, number, title)
            created = True
    else:
        pid = odoo_find_product(s, number)
        if pid == 0:
            if not ask_yes_no("No Odoo product with number \"%s\". Create it?" % number):
                return 0, 0, number, False, 0
            pid = odoo_create_product(s, number, title)
            created = True
    if pid and not tmpl:
        tmpl = odoo_template_of(s, pid)
    return pid, tmpl, number, created, template_tmpl


def _direct_send(s, design, comp, body, title, number, progress, pick):
    """Files straight to the Odoo product - no nesting, no RouteFab job."""
    progress(10, "Looking up the Odoo product %s..." % number)
    try:
        pid, tmpl, number, created, _ = _resolve_product(s, comp, title, number, pick)
    except Exception as e:
        err("Odoo error: %s" % e)
        return
    if not pid:
        err("Could not find or create the Odoo product.")
        return
    files = pick.get("files") or {}
    attached = upload_attachments(s, design, comp, body, tmpl, number, progress, files.get("dxf"), files.get("step"), files.get("cad"))
    progress(100, "Done.")
    progress.hide()
    msg("Odoo product %s: %s\n\nAttached: %s" % ("CREATED" if created else "updated", number, attached or "nothing (no file could be exported)"))


def _send_steps(s, design, comp, body, title, number, progress, pick=None, use_odoo=True):
    """use_odoo False = RouteFab only: thickness and material from Fusion, no Odoo product, nothing written to Odoo."""
    progress(3, "Reading the component...")

    # 1. Flat pattern DXF (created first: the thickness fallback measures it)
    progress(15, "Creating the flat pattern...")
    try:
        fp = ensure_flat_pattern(comp, body)
    except Exception as e:
        err("Flat pattern failed (is the body sheet metal with a planar face?): %s" % e)
        return
    fusion_thick = sheet_thickness_mm(comp, fp)

    # Odoo product first: its BOM sheet line (or the template product's) defines material + thickness + sheet.
    pid, tmpl, created = 0, 0, False
    sheet, sheet_source = None, ""
    if use_odoo:
        progress(25, "Looking up the Odoo product %s..." % number)
        try:
            pid, tmpl, number, created, template_tmpl = _resolve_product(s, comp, title, number, pick)
            if pid == 0:
                if pick:
                    err("Could not find or create the Odoo product.")
                return
            if s.get("USE_ODOO_SHEET"):
                sheet = odoo_sheet_of(s, tmpl)
                if sheet:
                    sheet_source = "product BOM"
                elif template_tmpl and odoo_sheet_of(s, template_tmpl):
                    sheet = odoo_sheet_of(s, template_tmpl)
                    sheet_source = "chosen template"
                elif s.get("TEMPLATE_NUMBER"):
                    tp = odoo_find_product(s, s["TEMPLATE_NUMBER"])
                    if tp > 0:
                        sheet = odoo_sheet_of(s, odoo_template_of(s, tp))
                        if sheet:
                            sheet_source = "template " + s["TEMPLATE_NUMBER"]
        except Exception as e:
            err("Odoo error: %s" % e)
            return

    sheet_product_id = 0
    if sheet:
        material = sheet["name"]
        thick = sheet["thick"]
        sheet_product_id = sheet.get("productId", 0)
        if fusion_thick > 0 and abs(fusion_thick - thick) > 0.05:
            if not ask_yes_no("Fusion thickness %s mm differs from the Odoo sheet %s mm (%s).\nUse the Odoo sheet thickness?"
                              % (num_str(fusion_thick), num_str(thick), sheet["name"])):
                thick = fusion_thick
    else:
        thick = fusion_thick
        if thick <= 0:
            thick = to_float(ask_text("Sheet metal thickness not found. Enter thickness in mm:", "2"))
            if thick <= 0:
                return
        material = body_material_name(body)
        if not material:
            material = ask_text("The body has no material. Enter the material name from the RouteFab database:", "Carbon steel")
            if not material:
                return
        sheet_source = "Fusion"
    gas = s.get("DEFAULT_GAS") or "O2"
    sh_w = sheet["w"] if sheet and sheet["w"] > 0 else to_float(s.get("SHEET_W"), 1250)
    sh_h = sheet["h"] if sheet and sheet["h"] > 0 else to_float(s.get("SHEET_H"), 2500)

    progress(40, "Exporting the flat pattern DXF...")
    dxf_path = os.path.join(tempfile.gettempdir(), "routefab_" + safe_name(number) + ".dxf")
    try:
        if not export_flat_dxf(design, fp, dxf_path):
            err("Flat pattern DXF export failed (does the component have a flat pattern?).")
            return
    except Exception as e:
        err("Flat pattern DXF export failed: %s" % e)
        return
    with open(dxf_path, "r", encoding="utf-8", errors="replace") as f:
        dxf = f.read()

    # 2. RouteFab
    part = {"id": number, "name": title, "dxf": dxf, "quantity": to_int(s.get("QUANTITY"), 1),
            "thicknessMm": thick, "material": material, "gas": gas}
    if use_odoo:
        part["odooProductId"] = pid
    body_json = {
        "parts": [part],
        "sheet": {"width": sh_w, "height": sh_h, "margin": to_float(s.get("SHEET_MARGIN"), 5)},
        "spacing": to_float(s.get("SPACING"), 5),
        "pricePerKg": to_float(s.get("PRICE_PER_KG"), 0),
        "fast": True,
    }
    if s.get("OPEN_APP"):
        job = dict(body_json)
        job["number"] = number
        job["source"] = "Fusion"
        if use_odoo and s.get("SEND_ODOO_FROM_APP"):
            odoo = {"url": s["ODOO_URL"], "apiKey": s.get("ODOO_API_KEY") or ""}
            if s.get("ODOO_DB"):
                odoo["db"] = s["ODOO_DB"]
            job["odoo"] = odoo
        if sheet_product_id > 0:
            job["sheetProductId"] = sheet_product_id
        progress(55, "Creating the RouteFab job (uploading the DXF)...")
        status, resp = lc_post(s, "/job", job)
        if status is None:
            return
        if status == 403:
            try:
                e = json.loads(resp).get("error") or ""
            except Exception:
                e = resp[:200]
            err("Your RouteFab plan does not include this: %s (laser.ucase.eu)" % (e[5:].strip() if e.startswith("plan") else e))
            return
        if status != 200:
            err("RouteFab /api/job error %s: %s" % (status, resp[:300]))
            return
        try:
            data = json.loads(resp)
        except Exception:
            data = {}
        job_id, job_url = data.get("id") or "", data.get("url") or ""
        if not job_id or not job_url:
            err("RouteFab did not return a job id.")
            return
        progress(65, "Opening RouteFab in the browser...")
        webbrowser.open(job_url)
        progress(100, "Done.")
        progress.hide()
        msg("RouteFab opened in the browser with %s (%s, %s mm, sheet %s x %s).\n\n%s"
            % (number, material, num_str(thick), num_str(sh_w), num_str(sh_h),
               "Nest it there, then download the cutting file (DXF) or the PDF report."
               if not use_odoo else
               "Nest it there and click \"Save to Odoo\" - weight, DXF, BOM sheet quantity and laser time go straight to Odoo."
               if s.get("SEND_ODOO_FROM_APP") else
               "Nest it there and click \"Save to Odoo\"; RouteFab writes the result to Odoo."))
        return

    # Silent quote
    progress(55, "Computing the quote on the RouteFab server...")
    status, resp = lc_post(s, "/quote", body_json)
    if status is None:
        return
    if status != 200:
        err("RouteFab /api/quote error %s: %s" % (status, resp[:300]))
        return
    try:
        data = json.loads(resp)
    except Exception:
        data = {}
    part = (data.get("parts") or [{}])[0]
    net_kg = part.get("netKgPerPart", 0)
    used_kg = part.get("usedKgPerPart", 0)
    secs = part.get("secPerPart", 0)
    price = part.get("pricePerPart", 0)
    per_sheet = part.get("partsPerSheet", 0)
    algo = part.get("algo") or ""
    warnings = part.get("warnings") or []
    warn_text = ", ".join(str(w) for w in warnings) if isinstance(warnings, list) else str(warnings)

    if not use_odoo:
        # RouteFab only: the numbers go into the component and on screen, nothing is written to Odoo
        set_attributes(comp, {"LC_NetKg": net_kg, "LC_UsedKg": used_kg, "LC_CutSec": secs, "LC_Price": price})
        msg("RouteFab quote: %s\n\nThickness %s mm, %s, %s\nSheet %s x %s mm\nNet weight: %s kg\nWith waste: %s kg\n"
            "Cutting time: %s s\nPrice: %s EUR\nParts per sheet: %s (%s)%s"
            % (number, num_str(thick), material, gas, num_str(sh_w), num_str(sh_h), net_kg, used_kg, secs, price,
               per_sheet, algo, ("\n\nWarning: " + warn_text) if warn_text else ""), "RouteFab")
        return

    # 3. Odoo: write results
    try:
        odoo_write(s, "product.product", pid, {"weight": net_kg})
        quote = {"netKg": net_kg, "usedKg": used_kg, "sec": secs, "price": price, "partsPerSheet": per_sheet,
                 "thicknessMm": thick, "material": material, "gas": gas, "algo": algo,
                 "date": datetime.datetime.now().strftime("%Y-%m-%d %H:%M")}
        try:
            odoo_write(s, "product.template", tmpl, {"x_studio_lasercam_quote": json.dumps(quote)})   # field may not exist
        except Exception:
            pass
        odoo_attach(s, "product.template", tmpl, safe_name(number) + ".dxf", dxf_path)
    except Exception as e:
        err("Odoo write error: %s" % e)
        return

    # 4. Into the component - visible in Fusion too (attributes, best effort)
    set_attributes(comp, {"LC_NetKg": net_kg, "LC_UsedKg": used_kg, "LC_CutSec": secs, "LC_Price": price})

    msg("Odoo product %s: %s\n\nThickness %s mm, %s, %s  [%s]\nSheet %s x %s mm\nNet weight: %s kg\nWith waste: %s kg\n"
        "Cutting time: %s s\nPrice: %s EUR\nParts per sheet: %s (%s)%s"
        % ("CREATED" if created else "updated", number, num_str(thick), material, gas, sheet_source,
           num_str(sh_w), num_str(sh_h), net_kg, used_kg, secs, price, per_sheet, algo,
           ("\n\nWarning: " + warn_text) if warn_text else ""), "RouteFab -> Odoo")


# ---------------- vault: the names of its parts ----------------
# The vault is a plain folder (setting PDM_VAULT, usually on a shared drive) that keeps every part and assembly once,
# by name, with its files. It is a place to keep files: what is sent to RouteFab is read from the model in Fusion and
# never from the vault. Here is only what the vault window needs to know a part of the vault in the Fusion model:
# one key for a name, and the record of a part by its name.
# Format: <vault>/vault.json (index) + <vault>/items/<name>/item.json.
_VAULT_EXT_RE = re.compile(r"\.(sldprt|sldasm|slddrw|step|stp|dxf|pdf|f3d|f3z|iges|igs|x_t|x_b|sat)$", re.IGNORECASE)


def vault_key(name):
    """One key for one part however the CAD system spells it: "101-PLATE.SLDPRT", "101-PLATE v3", "101-PLATE:2".
    The same rule as keyOf in pdm/vault.mjs."""
    s = re.sub(r"\s+", " ", str(name or "").strip())
    s = _VAULT_EXT_RE.sub("", s).strip()
    s = re.sub(r":\d+$", "", s)
    s = re.sub(r"\s*\(\d+\)$", "", s)
    s = re.sub(r"\s+v\d+$", "", s, flags=re.IGNORECASE).strip()
    return s.lower()


def vault_item(vault, name):
    """The vault's record of the part with that name (any spelling), or None."""
    if not vault:
        return None
    key = vault_key(name)
    entry = vault["items"].get(key)
    if entry is None:
        # A library (Toolbox) part arrives through STEP as "<library file>_<size>": the vault knows it by the size.
        best = ""
        for k in vault["items"]:
            if key.endswith("_" + k) and len(k) > len(best):
                best = k
        entry = vault["items"].get(best) if best else None
    if not isinstance(entry, dict):
        return None
    try:
        with open(os.path.join(vault["dir"], "items", str(entry.get("dir") or ""), "item.json"), "r", encoding="utf-8-sig") as f:
            rec = json.load(f)
        return rec if isinstance(rec, dict) and isinstance(rec.get("item"), dict) else None
    except Exception:
        return None


# ---------------- assembly: the whole product in one click ----------------
# The same road as the SolidWorks add-in: structure of the assembly + flat pattern of every sheet part + drawings +
# STEP models -> one RouteFab job; RouteFab opens with the whole product and creates it in Odoo from there.
# Everything that is sent is read from the model in Fusion: the structure, the data of a part (sheet metal rule, body
# material, threads), its flat pattern, its STEP and the PDF of its drawing. Nothing is taken from the vault.
ASM_MAX_PARTS = 300                        # limits of the RouteFab server (and of the SolidWorks add-in)
ASM_MAX_DXF_BYTES = 4 * 1024 * 1024
ASM_MAX_DRAWING_BYTES = 10 * 1024 * 1024
ASM_MAX_DRAWINGS_BYTES = 17 * 1024 * 1024
ASM_MAX_STEP_BYTES = 20 * 1024 * 1024
ASM_MAX_STEPS_BYTES = 88 * 1024 * 1024
ASM_MAX_STEPS = 280
_UNNAMED_RE = re.compile(r"^(untitled|\(unsaved\)|\d{4}-\d{2}-\d{2})", re.IGNORECASE)     # a document Fusion named itself


LOG_PATH = os.path.join(os.path.dirname(SETTINGS_PATH), "fusion-addin.log")


def log(text):
    """One line into %APPDATA%\\RouteFab\\fusion-addin.log (this PC only; no keys are ever written). When an assembly
    does not arrive as expected, this file tells what Fusion showed. Never fails the command."""
    try:
        os.makedirs(os.path.dirname(LOG_PATH), exist_ok=True)
        try:
            if os.path.getsize(LOG_PATH) > 512 * 1024:          # keep the newer half
                with open(LOG_PATH, "r", encoding="utf-8", errors="replace") as f:
                    tail = f.read()[-256 * 1024:]
                with open(LOG_PATH, "w", encoding="utf-8") as f:
                    f.write(tail[tail.find("\n") + 1:])
        except OSError:
            pass
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write("%s  %s\n" % (datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S"), text))
    except Exception:
        pass


def _each(coll):
    """Items of a Fusion collection (.count / .item); one unreadable item does not stop the rest."""
    try:
        n = coll.count
    except Exception:
        return
    for i in range(n):
        try:
            item = coll.item(i)
        except Exception:
            item = None
        if item is not None:
            yield item


def _comp_uid(comp):
    """What tells two components apart: the id Fusion gives a component (names may repeat) together with the name
    (linked copies or revisions of one design may share the id)."""
    name = str(getattr(comp, "name", "") or "")
    try:
        v = comp.id
        if v:
            return str(v) + "|" + name
    except Exception:
        pass
    return "name:" + name


def is_assembly(design):
    """A design with components. One component that holds the part itself is still a single part (as before)."""
    try:
        occs = list(_each(design.rootComponent.occurrences))
        if not occs:
            return False
        if len(occs) == 1 and occs[0].component.occurrences.count == 0:
            return False
        return True
    except Exception:
        return False


def assembly_design():
    """The active design when "Send" means the whole assembly: it has components and the user has not selected one
    body or one part to send alone. None otherwise (the single part road)."""
    try:
        design = adsk.fusion.Design.cast(_app.activeProduct)
        if not design or not is_assembly(design):
            return None
        sel = _ui.activeSelections
        if sel.count == 1:
            ent = sel.item(0).entity
            if adsk.fusion.BRepBody.cast(ent):
                return None
            occ = adsk.fusion.Occurrence.cast(ent)
            if occ and occ.component.occurrences.count == 0:
                return None
        return design
    except Exception:
        return None


def asm_root(root, vault=None):
    """The component that IS the product. Fusion puts the content of an opened STEP file into one component inside
    the document ("1000-X v1" -> "1000-X" -> the real tree): the inner one is the product when the document has
    its name, or no name of its own (an unsaved "Untitled" import). The vault window gives the vault too: there the
    inner one is also the product when the vault knows it and not the document.
    A document with another name of its own is a level of the product and stays."""
    try:
        occs = list(_each(root.occurrences))
        if len(occs) == 1:
            inner = occs[0].component
            if inner.occurrences.count > 0:
                outer_name, inner_name = clean_title(str(root.name or "")), clean_title(str(inner.name or ""))
                if vault_key(inner_name) == vault_key(outer_name):
                    return inner
                if not outer_name or _UNNAMED_RE.match(outer_name):
                    return inner
                if vault and vault_item(vault, inner_name) and not vault_item(vault, outer_name):
                    return inner
    except Exception:
        pass
    return root


def asm_tree(root):
    """Every component once: (nodes, root uid). nodes[uid] = {"comp", "name", "children": [(child uid, quantity in
    ONE parent)]} - children in the order of the browser tree."""
    nodes = {}

    def visit(comp):
        uid = _comp_uid(comp)
        if uid in nodes:
            return uid
        node = {"comp": comp, "name": clean_title(str(getattr(comp, "name", "") or "")), "children": []}
        nodes[uid] = node
        counts, order = {}, []
        try:
            occs = comp.occurrences
        except Exception:
            occs = None                 # a component Fusion cannot read stays in the tree as a part
        for occ in _each(occs):
            try:
                child = occ.component
            except Exception:
                child = None
            if child is None:
                continue
            cu = visit(child)
            if cu == uid:
                continue
            if cu not in counts:
                order.append(cu)
            counts[cu] = counts.get(cu, 0) + 1
        node["children"] = [(cu, counts[cu]) for cu in order]
        return uid

    return nodes, visit(root)


# ---------------- holes of a part: threads and countersinks read from the Fusion model ----------------
# Holes and countersinks are taken from the Fusion model the same way as from the SolidWorks model.
# Threads: the thread features of the component, and the thread a tapped hole of the Hole command keeps (Fusion makes
# a thread feature for it that is not shown in the timeline). Countersinks: the
# shape itself - a conical face of a hole that is wider than the hole it opens; that also covers a body that came
# through STEP and has no hole features. Nothing here may stop a sending: what cannot be read is left out and logged.
_COARSE_PITCH = {1.6: 0.35, 2.0: 0.4, 2.5: 0.45, 3.0: 0.5, 3.5: 0.6, 4.0: 0.7, 5.0: 0.8, 6.0: 1.0, 8.0: 1.25, 10.0: 1.5,
                 12.0: 1.75, 14.0: 2.0, 16.0: 2.0, 18.0: 2.5, 20.0: 2.5, 22.0: 2.5, 24.0: 3.0, 27.0: 3.0, 30.0: 3.5}
_HOLE_TOL = 1e-4                           # cm: two faces lie on one axis / touch along it


def thread_size(designation):
    """Fusion's thread designation as RouteFab names a thread: "M4x0.7" -> "M4" (the coarse pitch is not written,
    as in the SolidWorks data), "M8x1" stays, anything that is not metric is passed as Fusion names it."""
    s = str(designation or "").strip()
    m = re.match(r"^M\s*(\d+(?:\.\d+)?)\s*[xX]\s*(\d+(?:\.\d+)?)$", s)
    if not m:
        return s
    d, p = float(m.group(1)), float(m.group(2))
    name = "M%g" % d
    return name if abs(_COARSE_PITCH.get(d, -1.0) - p) < 1e-6 else "%sx%g" % (name, p)


def _xyz(p):
    return (float(p.x), float(p.y), float(p.z))


def _round_face(face):
    """A cylindrical or conical face as plain numbers (cm), None for any other face or one that cannot be read:
    {"cone", "r", "r0", "origin", "axis", "lo", "hi", "hole"}. "r" - the radius of the cylinder, for a cone the
    largest of its round edges and "r0" the smallest; "lo".."hi" - where the face lies along its axis; "hole" - the
    material is around it (a hole), not inside it (a pin)."""
    try:
        g = face.geometry
        if not (hasattr(g, "origin") and hasattr(g, "axis") and hasattr(g, "radius")):
            return None                                    # a cylinder and a cone have all three
        o, a = _xyz(g.origin), _xyz(g.axis)
        n = math.sqrt(sum(v * v for v in a))
        if n <= 0:
            return None
        a = tuple(v / n for v in a)
        first = [v for v in a if abs(v) > 1e-9][0]
        if first < 0:
            a = tuple(-v for v in a)                       # one direction for both ways an axis can be written
        along, radii = [], []
        for edge in _each(face.edges):
            try:
                eg = edge.geometry
                c, r = _xyz(eg.center), float(eg.radius)
            except Exception:
                continue                                   # a straight seam, an ellipse: no place on the axis
            along.append(sum(c[k] * a[k] for k in range(3)))
            radii.append(r)
        if not along:
            return None
        cone = hasattr(g, "halfAngle")
        p = _xyz(face.pointOnFace)
        res = face.evaluator.getNormalAtPoint(face.pointOnFace)
        normal = _xyz(res[1] if isinstance(res, (list, tuple)) else res)
        t = sum((p[k] - o[k]) * a[k] for k in range(3))
        radial = tuple(p[k] - o[k] - t * a[k] for k in range(3))
        return {"cone": cone, "r": max(radii) if cone else float(g.radius), "r0": min(radii) if cone else float(g.radius),
                "origin": o, "axis": a, "lo": min(along), "hi": max(along), "hole": sum(normal[k] * radial[k] for k in range(3)) < 0}
    except Exception:
        return None


def _same_axis(f, g):
    if abs(abs(sum(f["axis"][k] * g["axis"][k] for k in range(3))) - 1.0) > 1e-6:
        return False
    rel = tuple(g["origin"][k] - f["origin"][k] for k in range(3))
    t = sum(rel[k] * f["axis"][k] for k in range(3))
    return math.sqrt(sum((rel[k] - t * f["axis"][k]) ** 2 for k in range(3))) <= _HOLE_TOL


def _on_axes(faces):
    """Faces sorted into groups that share one axis."""
    groups = []
    for f in faces:
        for g in groups:
            if _same_axis(g[0], f):
                g.append(f)
                break
        else:
            groups.append([f])
    return groups


def _runs(faces):
    """Faces of one axis -> stretches that touch along it: the halves of one hole are one stretch, holes in two
    walls on one axis are two."""
    runs = []
    for f in sorted(faces, key=lambda x: x["lo"]):
        if runs and f["lo"] <= runs[-1]["hi"] + _HOLE_TOL:
            runs[-1]["hi"] = max(runs[-1]["hi"], f["hi"])
            runs[-1]["r"] = max(runs[-1]["r"], f["r"])
            runs[-1]["r0"] = min(runs[-1]["r0"], f["r0"])
        else:
            runs.append({"lo": f["lo"], "hi": f["hi"], "r": f["r"], "r0": f["r0"]})
    return runs


def count_holes(faces):
    """How many holes those cylindrical faces are."""
    return sum(len(_runs(g)) for g in _on_axes([f for f in faces if not f["cone"]]))


def count_countersinks(faces):
    """How many countersinks the faces of a part show: a conical face of a hole that opens from a smaller round edge
    to a larger one. In a thin sheet the cone may be the whole hole (no cylinder left). Not a countersink: the tip of
    a blind hole (it ends in a point, or the hole above it is as wide as its widest end) and the chamfer of a pin."""
    total = 0
    for group in _on_axes([f for f in faces if f["hole"]]):
        holes = [f for f in group if not f["cone"]]
        for run in _runs([f for f in group if f["cone"]]):
            if run["r0"] <= _HOLE_TOL or run["r"] - run["r0"] <= _HOLE_TOL:
                continue                                   # ends in a point / does not open
            if any(h["r"] >= run["r"] - _HOLE_TOL and h["lo"] <= run["hi"] + _HOLE_TOL and run["lo"] <= h["hi"] + _HOLE_TOL for h in holes):
                continue                                   # the hole itself is that wide: this is its bottom
            total += 1
    return total


def _thread_faces(feature):
    """The cylindrical faces a thread feature sits on, by whichever way Fusion gives them (a thread made by the Hole
    command has them on its hole feature)."""
    for get in (lambda: feature.faces, lambda: feature.hole.sideFaces, lambda: feature.inputCylindricalFaces):
        try:
            faces = [r for r in (_round_face(f) for f in _each(get())) if r and not r["cone"]]
        except Exception:
            faces = []
        if faces:
            return faces
    return []


def model_holes(comp):
    """Threads and countersinks as the Fusion model of the part has them:
    {"threads": [{"size", "count"}], "countersinks": n, "notes": [...]}; None when the model cannot be read."""
    try:
        faces = []
        for body in _each(comp.bRepBodies):
            for face in _each(body.faces):
                r = _round_face(face)
                if r:
                    faces.append(r)
        counts, order, notes = {}, [], []
        features = list(_each(comp.features.threadFeatures))
        try:
            for hole in _each(comp.features.holeFeatures):
                try:
                    tapped = None if getattr(hole, "isSuppressed", False) else hole.thread
                    if tapped is not None and not any(tapped is f or tapped == f for f in features):
                        features.append(tapped)
                except Exception:
                    continue
        except Exception:
            pass
        for feature in features:
            try:
                if getattr(feature, "isSuppressed", False):
                    continue
                info = feature.threadInfo
                if getattr(info, "isInternal", True) is False:
                    continue                               # a thread on a pin is not a tapped hole
                size = thread_size(info.threadDesignation)
            except Exception:
                continue
            if not size:
                continue
            n = count_holes(_thread_faces(feature))
            if n == 0:
                n = 1
                notes.append("thread %s: its holes could not be counted, taken as 1" % size)
            if size not in counts:
                order.append(size)
            counts[size] = counts.get(size, 0) + n
        return {"threads": [{"size": s, "count": counts[s]} for s in order], "countersinks": count_countersinks(faces), "notes": notes}
    except Exception:
        return None


def _holes_text(threads, countersinks):
    parts = ["%s x%d" % (t.get("size"), to_int(t.get("count"), 0)) for t in (threads or []) if isinstance(t, dict)]
    if countersinks:
        parts.append("countersinks %d" % to_int(countersinks, 0))
    return ", ".join(parts)


def _apply_model_holes(item, comp, name):
    """Puts the threads and countersinks of the Fusion model into the item of a made part."""
    if item.get("kind") in ("assembly", "purchased"):
        return
    got = model_holes(comp)
    if got is None:
        return
    if got["threads"]:
        item["threads"] = got["threads"]
    if got["countersinks"] > 0:
        item["countersinks"] = got["countersinks"]
    now = _holes_text(item.get("threads"), item.get("countersinks"))
    if now or got["notes"]:
        log("  \"%s\": holes from the model: %s%s" % (name, now or "none", ("; " + "; ".join(got["notes"])) if got["notes"] else ""))


def _fusion_item(comp, name, is_asm):
    """What Fusion itself knows about a component: the data of every item that is sent."""
    item = {"kind": "assembly" if is_asm else "other", "name": name}
    m = re.match(r"^(\d{3,})-", name)
    number = m.group(1) if m else ""
    if not number:
        try:
            pn = (comp.partNumber or "").strip()
            if pn and pn != comp.name and not re.match(r"^\d{4}-\d{2}-\d{2}", pn):
                number = pn
        except Exception:
            pass
    if number:
        item["number"] = number
    if is_asm:
        return item
    try:
        if comp.isLibraryItem is True:            # a part of Fusion's own fastener library: bought, not made
            item["kind"] = "purchased"
            return item
    except Exception:
        pass
    sheet_body = None
    try:
        sheet_body = sheet_metal_body(comp)
    except Exception:
        sheet_body = None
    first = sheet_body
    if first is None:
        for b in _each(comp.bRepBodies):
            first = b
            break
    try:
        material = body_material_name(first) if first is not None else ""
    except Exception:
        material = ""
    if material:
        item["material"] = material
    try:
        pp = comp.physicalProperties
        if pp.mass > 0:
            item["massKg"] = round(float(pp.mass), 5)                 # kg
        if pp.area > 0:
            item["areaM2"] = round(float(pp.area) / 10000.0, 6)       # cm2 -> m2
    except Exception:
        pass
    try:
        bb = comp.boundingBox
        size = [round(abs(bb.maxPoint.x - bb.minPoint.x) * 10.0, 3), round(abs(bb.maxPoint.y - bb.minPoint.y) * 10.0, 3),
                round(abs(bb.maxPoint.z - bb.minPoint.z) * 10.0, 3)]          # cm -> mm
        if all(v > 0 for v in size):
            item["sizeMm"] = size
    except Exception:
        pass
    if sheet_body is not None:
        try:
            t = sheet_thickness_mm(comp, None)
        except Exception:
            t = 0.0
        if t > 0:
            item["kind"] = "sheet"
            item["sheet"] = {"thicknessMm": t}
    return item


def asm_doc(nodes, root_uid, vault):
    """The assembly in the common format of RouteFab ("cad-assembly", the one every CAD add-in writes).
    Every item is described by what Fusion shows. The vault is given by the vault window only (the sending gives
    none) and tells one thing: which item of the vault a component is - its record and the name the vault has for it.
    Returns (document, info); info[item id] = {"comp", "record" (the vault's, or None), "name"}."""
    info, id_of, taken, by_record = {}, {}, set(), {}
    for uid, node in nodes.items():
        record = vault_item(vault, node["name"]) if vault else None
        name = str(record.get("name") or node["name"]) if record else node["name"]
        if record and str(record.get("key") or "") in by_record:
            id_of[uid] = by_record[str(record.get("key"))]      # two Fusion components that are one part of the vault
            continue
        base = vault_key(name) or "item"
        iid, n = base, 1
        while iid in taken:
            n += 1
            iid = "%s#%d" % (base, n)
        taken.add(iid)
        id_of[uid] = iid
        if record:
            by_record[str(record.get("key") or "")] = iid
        info[iid] = {"comp": node["comp"], "record": record, "name": name, "uid": uid}
    items = []
    for iid, meta in info.items():
        node, name = nodes[meta["uid"]], meta["name"]
        children, order = {}, []
        for cu, q in node["children"]:
            cid = id_of[cu]
            if cid == iid:
                continue
            if cid not in children:
                order.append(cid)
            children[cid] = children.get(cid, 0) + q
        is_asm = len(order) > 0
        item = _fusion_item(node["comp"], name, is_asm)
        if not is_asm:
            _apply_model_holes(item, node["comp"], name)
        if is_asm:
            item["children"] = [{"item": cid, "qty": children[cid]} for cid in order]
        out = {"id": iid}
        out.update(item)
        items.append(out)
    root_id = id_of[root_uid]
    source = {"cad": "fusion", "addinVersion": SUITE_VERSION, "file": info[root_id]["name"],
              "exportedAt": datetime.datetime.now().strftime("%Y-%m-%dT%H:%M:%S")}
    try:
        source["cadVersion"] = str(_app.version)
    except Exception:
        pass
    return {"format": "cad-assembly", "version": 1, "source": source, "root": root_id, "items": items}, info


def asm_quantities(doc):
    """How many of every item ONE finished product needs (quantities multiplied down the tree)."""
    by = dict((i["id"], i) for i in doc["items"])
    total = {}

    def add(iid, q, path):
        total[iid] = total.get(iid, 0) + q
        if iid in path:
            return
        for c in by.get(iid, {}).get("children") or []:
            add(c["item"], q * c["qty"], path + (iid,))

    add(doc["root"], 1, ())
    return total


def export_step(design, comp, path):
    """STEP of one component (a part or a whole sub-assembly)."""
    if os.path.isfile(path):
        os.remove(path)
    em = design.exportManager
    opts = em.createSTEPExportOptions(path, comp)
    if not opts:
        return False
    return bool(em.execute(opts)) and os.path.isfile(path)


BEND_LINE_TOL = 0.01      # cm: how far a piece may lie from the line of another piece and still be the same bend line


def count_bend_lines(pieces, thickness=0.0):
    """How many bends the pieces of bend lines stand for. pieces = [((x, y, z), (x, y, z)), ...] - the ends of every
    piece, thickness - of the sheet, in the same unit (0 = not known).
    A bend line that cut-outs split into pieces is one bend. The flat pattern gives every bend line on both faces of
    the sheet, one thickness apart: these two are one bend as well."""
    lines = []           # (a point of the line, its unit direction)
    for a, b in pieces:
        d = (b[0] - a[0], b[1] - a[1], b[2] - a[2])
        n = math.sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2])
        if n < 1e-9:
            continue

        def off(p, line):
            o, u = line
            w = (p[0] - o[0], p[1] - o[1], p[2] - o[2])
            c = (w[1] * u[2] - w[2] * u[1], w[2] * u[0] - w[0] * u[2], w[0] * u[1] - w[1] * u[0])
            return math.sqrt(c[0] * c[0] + c[1] * c[1] + c[2] * c[2])
        def same(line):
            da, db = off(a, line), off(b, line)
            if da <= BEND_LINE_TOL and db <= BEND_LINE_TOL:
                return True                                   # a piece of that line
            return thickness > 0 and abs(da - thickness) <= BEND_LINE_TOL and abs(db - thickness) <= BEND_LINE_TOL   # its other face
        if not any(same(line) for line in lines):
            lines.append((a, (d[0] / n, d[1] / n, d[2] / n)))
    return len(lines)


def flat_bends(comp):
    """How many bends a sheet metal component has: the bend lines of its flat pattern, one each.
    None = Fusion did not say (no flat pattern yet, or it cannot be read).
    A flat pattern with as many faces as the body is the body itself - no bends; its bend lines are not asked for."""
    try:
        fp = comp.flatPattern
        body = sheet_metal_body(comp)
        if not fp or body is None:
            return None
        if fp.flatBody.faces.count == body.faces.count:
            return 0
        lines = fp.bendLinesBody
        if not lines:
            return 0
        pieces = []
        for i in range(lines.edges.count):
            edge = lines.edges.item(i)
            a, b = edge.startVertex.geometry, edge.endVertex.geometry
            pieces.append(((a.x, a.y, a.z), (b.x, b.y, b.z)))
        try:
            # every piece in mm, so that a count that looks wrong can be traced to the lines Fusion gave
            mm = lambda p: "(%.1f, %.1f, %.1f)" % (p[0] * 10.0, p[1] * 10.0, p[2] * 10.0)
            log("    bend line pieces of the flat pattern (%d): %s" % (len(pieces), "; ".join(mm(a) + " - " + mm(b) for a, b in pieces)))
        except Exception:
            pass
        try:
            thickness = float(sheet_thickness_mm(comp, fp)) / 10.0      # mm -> cm, the unit of the pieces
        except Exception:
            thickness = 0.0
        return count_bend_lines(pieces, thickness)
    except Exception:
        return None


def _native_flat_dxf(design, comp, path):
    """Flat pattern of a Fusion sheet metal component -> DXF file path, or "" (not sheet metal, or Fusion failed)."""
    try:
        body = sheet_metal_body(comp)
        if body is None:
            return ""
        fp = ensure_flat_pattern(comp, body)
        return path if export_flat_dxf(design, fp, path) else ""
    except Exception:
        return ""


# ---------------- a plain solid that is a sheet part ----------------
# A part cut or bent from sheet may be a plain solid in Fusion (an imported body, a part modelled without the sheet
# metal tools). Fusion unfolds sheet metal only, so such a body is converted to sheet metal before the model is read:
# its thickness, its flat pattern and its kind then come from Fusion like those of any sheet metal part.
# Whether a body is a sheet part is not decided here. RouteFab is sent the STEP of the body and answers "sheet", "no"
# or "ask" - it cannot tell, the person is asked once and the answer is kept in the design with the part. Fusion's own
# conversion has the last word. The conversion changes the design: the closing message names every converted part.
SHAPES = ("sheet", "ask", "no")


def plain_solid(comp):
    """The one plain solid body of a part, or None: a bought part, a sheet metal body, a surface, several bodies."""
    try:
        if getattr(comp, "isLibraryItem", False) is True:
            return None
        bodies = list(_each(comp.bRepBodies))
        if len(bodies) != 1:
            return None
        body = bodies[0]
        if getattr(body, "isSheetMetal", False) or not getattr(body, "isSolid", True):
            return None
        return body
    except Exception:
        return None


def ask_shape(s, step_path, name):
    """RouteFab's word on the body in that STEP file: ("sheet" | "ask" | "no", thickness in mm).
    (None, why) - RouteFab gave no answer; (None, None) - there is no RouteFab session (the user was told)."""
    try:
        with open(step_path, "rb") as f:
            b64 = base64.b64encode(f.read()).decode("ascii")
    except Exception:
        return None, "the STEP file could not be read"
    status, resp = lc_post(s, "/shape", {"name": safe_name(name) + ".step", "step_b64": b64})
    if status is None:
        return None, None
    if status in (413, 422):
        return "no", 0.0                # RouteFab cannot read this one body: not a reason to stop asking about the rest
    if status != 200:
        return None, "HTTP %s" % status
    try:
        data = json.loads(resp)
        shape = data.get("shape")
    except Exception:
        shape = None
    if shape not in SHAPES:
        return None, "an answer that could not be read"
    return shape, to_float(data.get("thickness"))


def _sheet_rule(design, material):
    """The sheet metal rule of Fusion's library for the material of the body: stainless steel, aluminium, otherwise
    steel; the metric one first. Nothing fits - the first rule there is (Fusion sets the thickness from the body
    anyway). None - the library has no rules."""
    try:
        rules = list(_each(design.librarySheetMetalRules))
    except Exception:
        rules = []
    if not rules:
        return None
    m = str(material or "").lower()
    want = "stainless" if "stainless" in m else "alumin" if "alumin" in m else "steel"
    for metric in (True, False):
        for rule in rules:
            low = str(getattr(rule, "name", "") or "").lower()
            if want in low and (want != "steel" or "stainless" not in low) and (("(mm)" in low) == metric):
                return rule
    return rules[0]


def make_sheet_metal(design, comp, body):
    """Converts the plain solid body of a part to Fusion sheet metal; its largest flat face is the base.
    Returns ("done", "") or ("failed", what stopped it)."""
    if not hasattr(body, "convertToSheetMetal"):
        return ("failed", "this Fusion cannot convert a body to sheet metal yet (update Fusion)")
    rule = _sheet_rule(design, body_material_name(body))
    if rule is None:
        return ("failed", "Fusion's library has no sheet metal rules")
    face = largest_planar_face(body)
    if face is None:
        return ("failed", "the body has no flat face")
    why = ""
    for activate in (False, True):      # a body inside another component may need that component to be the active one
        if activate:
            try:
                occs = design.rootComponent.allOccurrencesByComponent(comp)
                if occs.count == 0:
                    break
                occs.item(0).activate()
                face = largest_planar_face(body) or face
            except Exception:
                break
        try:
            body.convertToSheetMetal(face, rule)
            if getattr(body, "isSheetMetal", False):
                return ("done", "")
            why = "Fusion took the command but the body is still not sheet metal"
        except Exception as e:
            text = str(e).strip()
            why = text.splitlines()[0][:200] if text else type(e).__name__
        finally:
            if activate:
                try:
                    design.activateRootComponent()
                except Exception:
                    pass
    return ("failed", why)


def _said_sheet(comp, name, t_mm):
    """The person's word on a body RouteFab cannot tell about. Asked once: the answer is kept in the design, with
    the part."""
    said = _attr(comp, "sheetPart")
    if said not in ("yes", "no"):
        yes = ask_yes_no("RouteFab cannot tell whether \"%s\" (a flat body %s mm thick) is cut from sheet.\n\nIs it cut from sheet?\n\n"
                         "Yes - it becomes Fusion sheet metal and is sent with its flat pattern.\n"
                         "No - it is sent with its STEP only.\n\nThe answer is kept in the design." % (name, num_str(t_mm)))
        said = "yes" if yes else "no"
        _set_attr(comp, "sheetPart", said)
    return said == "yes"


def convert_plain_sheets(s, design, nodes, tmp, progress):
    """Before the model is read: RouteFab is asked about every part that is one plain solid, and what it takes for a
    sheet part becomes Fusion sheet metal. A part the person once said is not cut from sheet is not asked about again.
    Returns {"done": ["name (2 mm)"], "failed": ["name: why"], "unasked": why RouteFab gave no answer ("" - it did),
    "stop": True - there is no RouteFab session, "steps": {component uid: the STEP file made for the question}}."""
    out = {"done": [], "failed": [], "unasked": "", "stop": False, "steps": {}}
    todo = [(uid, node) for uid, node in nodes.items()
            if not node["children"] and plain_solid(node["comp"]) is not None and _attr(node["comp"], "sheetPart") != "no"]
    if not todo:
        return out
    folder = os.path.join(tmp, "shape")
    if not os.path.isdir(folder):
        os.makedirs(folder)
    for i, (uid, node) in enumerate(todo):
        comp, name = node["comp"], node["name"]
        progress(2 + int(6.0 * i / len(todo)), "Sheet part or not? %d of %d: %s" % (i + 1, len(todo), name))
        path = os.path.join(folder, "%d.step" % i)
        try:
            made = export_step(design, comp, path)
        except Exception:
            made = False
        if not made:
            continue                    # the sending reports a STEP that cannot be exported
        out["steps"][uid] = path
        shape, t = ask_shape(s, path, name)
        if shape is None:
            if t is None:
                out["stop"] = True
            else:
                out["unasked"] = t
                log("  RouteFab did not say whether \"%s\" is a sheet part: %s" % (name, t))
            break
        log("  \"%s\": RouteFab says %s%s" % (name, shape, ", %s mm" % num_str(t) if shape != "no" else ""))
        if shape == "no" or (shape == "ask" and not _said_sheet(comp, name, t)):
            continue
        state, why = make_sheet_metal(design, comp, plain_solid(comp))
        if state == "done":
            out["done"].append("%s (%s mm)" % (name, num_str(t)))
            log("  \"%s\": converted to sheet metal" % name)
        else:
            out["failed"].append("%s: %s" % (name, why))
            log("  \"%s\": not converted: %s" % (name, why))
    return out


# ---------------- drawings: the PDF Fusion makes from its own drawing ----------------
# A drawing is a document of its own in Fusion's storage that points at the design it was made from. The drawings of
# the design that is sent (and of the designs linked into it) are found there, each one is opened, exported as PDF
# and closed again.
def fusion_drawings(design):
    """The drawings Fusion keeps of this design and of the designs linked into it:
    [{"name": the drawing's, "of": the name of the design it was made from, "file": its file in Fusion's storage}].
    A design that was never saved has none. Never raises."""
    files = []
    try:
        document = design.parentDocument
    except Exception:
        return []
    try:
        if document.isSaved:
            files.append(document.dataFile)
    except Exception:
        pass
    try:
        for ref in _each(document.allDocumentReferences):
            try:
                files.append(ref.dataFile)
            except Exception:
                pass
    except Exception:
        pass
    found, seen = [], set()
    for f in files:
        try:
            of = str(f.name or "")
            for d in _each(f.parentReferences):          # whatever points at the design: drawings, and assemblies it is in
                if str(d.fileExtension or "").lower().lstrip(".") != "f2d":
                    continue
                key = str(d.id or d.name)
                if key in seen:
                    continue
                seen.add(key)
                found.append({"name": str(d.name or ""), "of": of, "file": d})
        except Exception:
            continue
    return found


def _drawing_title(name):
    """The name of a drawing without what Fusion adds to it: "101-PLATE Drawing v2" -> "101-PLATE"."""
    return re.sub(r"\s+drawing(\s*\(?\d+\)?)?$", "", clean_title(str(name or "")), flags=re.IGNORECASE)


def match_drawings(drawings, names):
    """Which drawing is whose: ({item name: drawing}, [names of the drawings that fit no item]).
    A drawing named after an item is the drawing of that item ("101-PLATE Drawing" -> 101-PLATE). The one other
    drawing of a design is the drawing of the item with the name of that design. A part that is sent alone takes
    the only drawing there is, whatever its name."""
    by_key = {}
    for n in names:
        by_key.setdefault(vault_key(n), n)
    matched, rest = {}, []
    for d in drawings:
        n = by_key.get(vault_key(_drawing_title(d["name"])))
        if n and n not in matched:
            matched[n] = d
        else:
            rest.append(d)
    per_design, loose = {}, []
    for d in rest:
        per_design.setdefault(vault_key(d["of"]), []).append(d)
    for key, ds in per_design.items():
        n = by_key.get(key)
        if n and n not in matched and len(ds) == 1:
            matched[n] = ds[0]
        else:
            loose.extend(ds)
    if len(names) == 1 and names[0] not in matched and len(loose) == 1:
        matched[names[0]] = loose.pop()
    return matched, [d["name"] for d in loose]


def export_drawing_pdf(data_file, path):
    """PDF of one drawing of Fusion's storage; True when the file was written. Fusion exports a drawing only while
    it is open: it is opened, exported and closed again without saving. One the person has open is used as it is and
    stays open. Works only outside a command (see run_after_command)."""
    api = getattr(adsk, "drawing", None)
    if api is None:
        return False
    doc, opened_here = None, False
    for d in _each(_app.documents):
        try:
            if d.dataFile.id == data_file.id:
                doc = d
                break
        except Exception:
            continue                                     # a document that was never saved has no file
    if doc is None:
        doc = _app.documents.open(data_file, True)
        opened_here = True
    if not doc:
        return False
    try:
        drawing_doc = api.DrawingDocument.cast(doc)
        if not drawing_doc:
            return False
        if os.path.isfile(path):
            os.remove(path)
        em = drawing_doc.drawing.exportManager
        opts = em.createPDFExportOptions(path)
        if not opts:
            return False
        opts.openPDF = False
        return bool(em.execute(opts)) and os.path.isfile(path)
    finally:
        if opened_here:
            try:
                doc.close(False)
            except Exception:
                log("drawing \"%s\" could not be closed\n%s" % (getattr(data_file, "name", ""), traceback.format_exc()))


def _show_again(design):
    """After drawings were opened: the design the person works in is the document in front again."""
    try:
        document = design.parentDocument
        if not document.isActive:
            document.activate()
    except Exception:
        pass


def asm_collect(s, design, doc, info, tmp, progress, ready=None):
    """Files of every item, all made by Fusion from the model that is sent: the flat pattern of a sheet metal part,
    the STEP of every item that is not bought, the PDF of the drawings Fusion keeps of the design.
    ready = {component uid: a STEP file Fusion already made of it in this sending}: it is not exported twice.
    One part that fails never stops the rest; what is missing is listed for the user."""
    qty = asm_quantities(doc)
    gas = s.get("DEFAULT_GAS") or "O2"
    want_step = bool(s.get("EXPORT_STEP", True))
    out = {"parts": [], "drawings": [], "steps": [], "no_flat": [], "skipped": [], "loose_drawings": []}
    seen = set()
    names = []
    steps_bytes = 0
    n = len(doc["items"])
    for i, item in enumerate(doc["items"]):
        iid = item["id"]
        name = str(item.get("name") or iid)
        comp = info[iid]["comp"]
        if name.lower() in seen:
            continue                    # a second component of the same name: its files would collide
        seen.add(name.lower())
        names.append(name)
        progress(8 + int(52.0 * i / max(n, 1)), "Item %d of %d: %s" % (i + 1, n, name))

        if item.get("kind") == "sheet" and qty.get(iid, 0) > 0:
            dxf_path = _native_flat_dxf(design, comp, os.path.join(tmp, safe_name(name) + ".dxf"))
            thick = to_float((item.get("sheet") or {}).get("thicknessMm"))
            bends = flat_bends(comp) if dxf_path else None
            if bends is not None and isinstance(item.get("sheet"), dict):
                item["sheet"]["bends"] = bends
                log("  \"%s\": bends on the flat pattern: %d" % (name, bends))
            ok = False
            try:
                if dxf_path and thick > 0 and len(out["parts"]) < ASM_MAX_PARTS and os.path.getsize(dxf_path) <= ASM_MAX_DXF_BYTES:
                    with open(dxf_path, "r", encoding="utf-8", errors="replace") as f:
                        dxf = f.read()
                    out["parts"].append({"id": name, "name": name, "dxf": dxf, "quantity": max(1, int(round(qty[iid]))),
                                         "thicknessMm": thick, "material": str(item.get("material") or "Carbon steel"), "gas": gas})
                    ok = True
            except Exception:
                ok = False
            if not ok:
                out["no_flat"].append(name)

        if want_step and item.get("kind") != "purchased":
            step_path = os.path.join(tmp, safe_name(name) + ".step")
            have = (ready or {}).get(_comp_uid(comp))
            try:
                if have and os.path.isfile(have):
                    os.replace(have, step_path)
                    made = True
                else:
                    made = export_step(design, comp, step_path)
            except Exception:
                made = False
            if not made:
                out["skipped"].append(name + " (STEP export failed)")
                continue
            try:
                size = os.path.getsize(step_path)
            except Exception:
                size = ASM_MAX_STEP_BYTES + 1
            if size > ASM_MAX_STEP_BYTES or steps_bytes + size > ASM_MAX_STEPS_BYTES or len(out["steps"]) >= ASM_MAX_STEPS:
                out["skipped"].append(name + " (STEP too large)")
            else:
                steps_bytes += size
                out["steps"].append((name + ".step", step_path))

    # The drawings come last: Fusion shows each one while it is exported, and the model is not needed any more.
    whose, out["loose_drawings"] = match_drawings(fusion_drawings(design), names)
    todo = [name for name in names if name in whose]
    drawings_bytes = 0
    for k, name in enumerate(todo):
        if not _outside_command:
            out["skipped"].append(name + " (drawing not exported: Fusion opens a drawing only after the command)")
            continue
        progress(60 + int(10.0 * k / len(todo)), "Drawing %d of %d: %s" % (k + 1, len(todo), name))
        pdf_path = os.path.join(tmp, safe_name(name) + ".pdf")
        try:
            made = export_drawing_pdf(whose[name]["file"], pdf_path)
        except Exception:
            made = False
            log("drawing \"%s\" of %s failed\n%s" % (whose[name]["name"], name, traceback.format_exc()))
        if not made:
            out["skipped"].append(name + " (drawing not exported)")
            continue
        try:
            size = os.path.getsize(pdf_path)
            with open(pdf_path, "rb") as f:
                data = f.read()
            if data[:4] == b"%PDF" and size <= ASM_MAX_DRAWING_BYTES and drawings_bytes + size <= ASM_MAX_DRAWINGS_BYTES:
                drawings_bytes += size
                out["drawings"].append({"name": name + ".pdf", "b64": base64.b64encode(data).decode("ascii")})
            else:
                out["skipped"].append(name + " (drawing too large)")
        except Exception:
            out["skipped"].append(name + " (drawing not readable)")
    if todo and _outside_command:
        _show_again(design)
    return out


# ---------------- after the command ----------------
# Fusion cannot open or close a document while a command runs, and a drawing gives its PDF only while it is open.
# So the sending is not done inside the command of the button: the command fires a custom event, Fusion delivers it
# when it is idle again - right after the command - and the work is done there.
LATER_EVENT_ID = "RouteFabAfterCommand"
_later = []                     # the work that waits for Fusion to be idle
_later_event = None             # the custom event; None = Fusion gave none and the work runs inside the command
_outside_command = False        # True while the work runs after the command: documents may be opened and closed
_CustomHandlerBase = getattr(adsk.core, "CustomEventHandler", object)


def run_after_command(fn):
    """Runs fn right after the command that is running now. Without the custom event fn runs at once."""
    if _later_event is not None:
        _later.append(fn)
        try:
            if _app.fireCustomEvent(LATER_EVENT_ID):
                return
        except Exception:
            pass
        _later.remove(fn)
    fn()


class LaterHandler(_CustomHandlerBase):
    def notify(self, args):
        global _outside_command
        while _later:
            fn = _later.pop(0)
            _outside_command = True
            try:
                fn()
            except Exception:
                _ui.messageBox("RouteFab failed:\n" + traceback.format_exc())
            finally:
                _outside_command = False


def start_later():
    """Registers the custom event (when the add-in starts)."""
    global _later_event
    try:
        _app.unregisterCustomEvent(LATER_EVENT_ID)       # one left behind by an add-in that did not stop cleanly
    except Exception:
        pass
    try:
        _later_event = _app.registerCustomEvent(LATER_EVENT_ID)
        h = LaterHandler()
        _later_event.add(h)
        _handlers.append(h)
    except Exception:
        _later_event = None
        log("the custom event could not be registered: the sending runs inside the command, without drawings\n" + traceback.format_exc())


def send_assembly(s, design, use_odoo=True, root=None):
    """The whole assembly (or the one part `root`) -> one RouteFab job (structure, flat patterns, drawings, STEP),
    RouteFab opens in the browser. The work is done right after the command (run_after_command)."""
    def work():
        product = root if root is not None else asm_root(design.rootComponent)
        progress = _Progress(clean_title(str(product.name or "assembly")))
        try:
            _send_assembly_steps(s, design, product, progress, use_odoo)
        except Exception:
            log("assembly send failed\n" + traceback.format_exc())
            raise
        finally:
            progress.hide()
        after_command(s)
    run_after_command(work)


def _send_assembly_steps(s, design, root, progress, use_odoo):
    progress(2, "Reading the assembly...")
    nodes, root_uid = asm_tree(root)
    # A single part goes this road too: it is the product and its only part.
    single = not nodes[root_uid]["children"]
    if single and (not nodes[root_uid]["name"] or re.match(r"^\d{4}-\d{2}-\d{2}", nodes[root_uid]["name"])):
        nodes[root_uid]["name"] = "part"            # an unsaved document: Fusion names it with a date stamp
    tmp = tempfile.mkdtemp(prefix="routefab_asm_")
    sheets = convert_plain_sheets(s, design, nodes, tmp, progress)
    if sheets["stop"]:
        return
    doc, info = asm_doc(nodes, root_uid, None)
    number = info[doc["root"]]["name"]
    try:
        doc_name = str(design.rootComponent.name or "")
    except Exception:
        doc_name = ""
    log("%s send: document \"%s\", product \"%s\", %d components" % ("part" if single else "assembly", doc_name, number, len(nodes)))
    for item in doc["items"]:
        log("  \"%s\" (%s)" % (str(getattr(info[item["id"]]["comp"], "name", "") or ""), item.get("kind")))
    got = asm_collect(s, design, doc, info, tmp, progress, sheets["steps"])
    if single:
        for p in got["parts"]:
            p["quantity"] = max(1, to_int(s.get("QUANTITY"), 1))     # the "Quantity" of the settings, as before

    body = {
        "parts": got["parts"],
        "sheet": {"width": to_float(s.get("SHEET_W"), 1250), "height": to_float(s.get("SHEET_H"), 2500), "margin": to_float(s.get("SHEET_MARGIN"), 5)},
        "spacing": to_float(s.get("SPACING"), 5),
        "pricePerKg": to_float(s.get("PRICE_PER_KG"), 0),
        "fast": True,
        "number": number,
        "source": "Fusion",
        "assembly": doc,
    }
    if got["drawings"]:
        body["drawings"] = got["drawings"]
    if use_odoo and s.get("SEND_ODOO_FROM_APP") and str(s.get("ODOO_URL") or "").strip() and str(s.get("ODOO_API_KEY") or "").strip():
        odoo = {"url": s["ODOO_URL"], "apiKey": s.get("ODOO_API_KEY") or ""}
        if s.get("ODOO_DB"):
            odoo["db"] = s["ODOO_DB"]
        body["odoo"] = odoo

    progress(72, "Creating the RouteFab job (%d flat patterns, %d drawings)..." % (len(got["parts"]), len(got["drawings"])))
    status, resp = lc_post(s, "/job", body)
    if status is None:
        return
    if status == 403:
        try:
            e = json.loads(resp).get("error") or ""
        except Exception:
            e = resp[:200]
        err("Your RouteFab plan does not include this: %s (laser.ucase.eu)" % (e[5:].strip() if e.startswith("plan") else e))
        return
    if status != 200:
        log("job refused: HTTP %s %s" % (status, resp[:300]))
        err("RouteFab /api/job error %s: %s" % (status, resp[:300]))
        return
    try:
        data = json.loads(resp)
    except Exception:
        data = {}
    job_id, job_url = data.get("id") or "", data.get("url") or ""
    if not job_id or not job_url:
        log("job answer without an id")
        err("RouteFab did not return a job id.")
        return

    # STEP files are added to the job one by one (they would not fit into the one request next to the drawings),
    # before the browser opens. A failed upload does not stop the sending.
    sent, failed = 0, []
    steps = got["steps"]
    for i, (name, path) in enumerate(steps):
        progress(74 + int(20.0 * i / max(len(steps), 1)), "Uploading STEP %d of %d: %s" % (i + 1, len(steps), name))
        try:
            with open(path, "rb") as f:
                b64 = base64.b64encode(f.read()).decode("ascii")
            st, _resp = lc_post(s, "/job/%s/step" % job_id, {"name": name, "b64": b64})
            if st == 200:
                sent += 1
            else:
                failed.append(name)
        except Exception:
            failed.append(name)

    log("job %s: %d flat patterns, %d drawings, %d of %d STEP" % (job_id, len(got["parts"]), len(got["drawings"]), sent, len(steps)))
    for label, names in (("no flat pattern", got["no_flat"]), ("STEP not uploaded", failed), ("left out", got["skipped"]),
                         ("drawings that fit no part", got["loose_drawings"])):
        if names:
            log("  %s: %s" % (label, ", ".join(names)))

    progress(96, "Opening RouteFab in the browser...")
    webbrowser.open(job_url)
    progress(100, "Done.")
    progress.hide()

    def some(names, limit=8):
        return ", ".join(names[:limit]) + (" and %d more" % (len(names) - limit) if len(names) > limit else "")

    if single:
        lines = ["RouteFab opened in the browser with the part %s: %d flat pattern, %d drawing, %d STEP."
                 % (number, len(got["parts"]), len(got["drawings"]), sent)]
    else:
        lines = ["RouteFab opened in the browser with the assembly %s: %d items, %d flat patterns, %d drawings, %d STEP."
                 % (number, len(doc["items"]), len(got["parts"]), len(got["drawings"]), sent)]
    if sheets["done"]:
        lines.append("Converted to sheet metal in Fusion: %s. They were plain solids that RouteFab took for sheet parts. The design is changed: save it to keep that."
                     % some(sheets["done"]))
    if sheets["failed"]:
        lines.append("A sheet part by RouteFab, but Fusion could not convert it: %s. Sent with its STEP, without a flat pattern." % some(sheets["failed"]))
    if sheets["unasked"]:
        lines.append("RouteFab did not say which plain solids are sheet parts (%s): they were sent as they are, with their STEP only."
                     % sheets["unasked"])
    if got["no_flat"]:
        lines.append("No flat pattern for %d sheet part(s): %s. Fusion could not unfold them. RouteFab marks them; their weight stays approximate."
                     % (len(got["no_flat"]), some(got["no_flat"])))
    if got["loose_drawings"]:
        lines.append("Drawings in Fusion that fit no part by name: %s. Name a drawing after its part (\"<part name> Drawing\") and send again."
                     % some(got["loose_drawings"]))
    if failed:
        lines.append("%d STEP file(s) could not be uploaded: %s." % (len(failed), some(failed)))
    if got["skipped"]:
        lines.append("Left out: %s." % some(got["skipped"]))
    if single:
        lines.append("Check the part there and nest it" + (", then create the product in Odoo." if "odoo" in body else "."))
    else:
        lines.append("Check the product tree there, nest the flat patterns, then create the product in Odoo.")
    msg("\n\n".join(lines))


# ---------------- vault window: open, take ownership, check in ----------------
# The "Vault" button shows a panel with what the vault holds - the way SolidWorks Workgroup PDM shows its vault:
# a tree of products with revision and owner. From it a model is OPENED (a copy lands in the working folder and Fusion
# opens the copy; the vault's own files are read-only and never edited), ownership is TAKEN (one owner at a time) and
# the owner CHECKS IN: the open design is exported and becomes the next revision. The rules are in lcvault.py; here is
# only what needs Fusion. The panel is an HTML page (vault.html) that asks pdm_dispatch for everything.
PALETTE_ID = "RouteFab_VaultPalette"
ATTR_GROUP = "RouteFab"                 # attributes on the design: which vault item it is, which revision was opened
OLD_ATTR_GROUP = "LaserCAM"             # the same, written by versions before 1.17: still read
PDM_FILE_KINDS = ("step", "dxf", "pdf", "cad", "f3d", "file")


class _NoVault(lcvault.VaultError):
    """No usable vault folder: the window offers the settings instead of a list."""


def pdm_work_dir(s):
    return str(s.get("PDM_WORKDIR") or "").strip() or own_folder(os.path.join(os.path.expanduser("~"), "Documents"), "RouteFab Vault", "LaserCAM Vault")


def pdm_vault(s):
    path = str(s.get("PDM_VAULT") or "").strip()
    if not path:
        raise _NoVault('No vault folder is set. Open RouteFab Settings and fill in "Vault folder".')
    try:
        return lcvault.open_vault(path)
    except lcvault.VaultError as e:
        raise _NoVault(str(e))


def _ro(vault):
    """The vault in the shape the read-only helpers above (vault_item, asm_root, asm_doc) take."""
    return {"dir": vault["dir"], "items": vault["index"]["items"]}


def pdm_design():
    try:
        return adsk.fusion.Design.cast(_app.activeProduct)
    except Exception:
        return None


def _attr(design, name):
    for group in (ATTR_GROUP, OLD_ATTR_GROUP):
        try:
            a = design.attributes.itemByName(group, name)
            if a:
                return str(a.value)
        except Exception:
            pass
    return ""


def _set_attr(design, name, value):
    try:
        design.attributes.add(ATTR_GROUP, name, str(value))
    except Exception:
        pass


def pdm_active(vault):
    """The open design as the vault sees it: {"design", "root", "name", "record"}, or None when no design is open.
    A document opened from the vault carries the item's name (an attribute set at Open); any other design is known by
    the name of its product component."""
    design = pdm_design()
    if not design:
        return None
    tagged = _attr(design, "vaultItem")
    record = lcvault.read_item(vault, tagged) if tagged else None
    root = asm_root(design.rootComponent, _ro(vault))
    if record is not None:
        # Fusion wraps an opened file in a document component ("Untitled" -> the part): step in to the item itself
        comp = root
        for _ in range(4):
            if vault_key(clean_title(str(getattr(comp, "name", "") or ""))) == record["key"]:
                root = comp
                break
            occs = list(_each(getattr(comp, "occurrences", None)))
            if len(occs) != 1:
                break
            comp = occs[0].component
    shown = clean_title(str(getattr(root, "name", "") or ""))
    if record is None:
        record = lcvault.find_item(vault, shown)
    return {"design": design, "root": root, "name": record["name"] if record else shown, "record": record}


def pdm_import_document(path, kind):
    """Opens a file of the working folder as a new Fusion document; returns its design."""
    im = _app.importManager
    opts = im.createFusionArchiveImportOptions(path) if kind == "f3d" else im.createSTEPImportOptions(path)
    if not im.importToNewDocument(opts):
        raise lcvault.VaultError("Fusion could not open %s" % path)
    return adsk.fusion.Design.cast(_app.activeProduct)


def pdm_export_model(design, root, step_path, f3d_path):
    """The open design as files for a check-in: {"step": path, "f3d": path} - a kind Fusion could not write is left out.
    The Fusion archive keeps the design history; the STEP is what every other program reads."""
    out = {}
    for path in (step_path, f3d_path):
        if os.path.isfile(path):
            os.chmod(path, 0o666)                   # a read-only copy from an earlier Open
    ok = False
    try:
        ok = export_step(design, root, step_path)
    except Exception:
        ok = False
    if not ok:
        try:
            ok = export_step(design, design.rootComponent, step_path)
        except Exception:
            log("vault window: STEP export failed\n" + traceback.format_exc())
            ok = False
    if ok:
        out["step"] = step_path
    try:
        if os.path.isfile(f3d_path):
            os.remove(f3d_path)
        em = design.exportManager
        opts = em.createFusionArchiveExportOptions(f3d_path)
        if opts and em.execute(opts) and os.path.isfile(f3d_path):
            out["f3d"] = f3d_path
    except Exception:
        log("vault window: Fusion archive export failed\n" + traceback.format_exc())
    return out


def pdm_start_file(path):
    os.startfile(path)                              # the program Windows uses for that kind of file


def pdm_show_in_folder(path):
    """The folder of the file in Windows Explorer, with the file marked."""
    subprocess.Popen(["explorer", "/select,", os.path.normpath(path)])


def pdm_cad_version():
    """The release of the running Fusion, as it is written with a revision ("" when it cannot be read)."""
    try:
        return str(_app.version or "")
    except Exception:
        return ""


def pdm_cloud_project():
    """The Fusion project a document of the vault is saved in: the one that is active in the data panel; when Fusion
    names none (the data panel shows no project - reading it fails then), the project the person works in now, told
    by another open document that is saved. None when there is neither."""
    data = _app.data
    for read in (lambda: data.activeProject, lambda: data.activeFolder.parentProject):
        try:
            project = read()
            if project:
                return project
        except Exception:
            pass
    try:
        docs = _app.documents
        count = docs.count
    except Exception:
        return None
    for i in range(count):
        try:
            f = docs.item(i).dataFile                # fails for a document that was never saved
            if f and f.parentProject:
                return f.parentProject
        except Exception:
            continue
    return None


def pdm_cloud_save(design, name, text):
    """A check-in also saves the document in Fusion's own storage, so the two do not drift apart: a document that is
    saved there already gets its next version; one that never was (opened from the vault, or new) is saved under the
    item's name in the project that is active in Fusion's data panel. Returns the sentence for the person.
    The vault's revision is made first and does not depend on this: without a connection only this part fails."""
    try:
        doc = design.parentDocument
        if doc.isSaved:
            return "Saved in Fusion." if doc.save(text) else "Not saved in Fusion: save it there yourself."
        project = pdm_cloud_project()
        if project is None:
            return "Not saved in Fusion: no project is open there. Pick one in the data panel and save."
        folders = project.rootFolder.dataFolders
        folder = folders.itemByName(CLOUD_FOLDER) or folders.add(CLOUD_FOLDER) or project.rootFolder
        if doc.saveAs(name, folder, text, ""):
            return "Saved in Fusion: %s / %s." % (project.name, folder.name)
        return "Not saved in Fusion: save it there yourself."
    except Exception:
        log("vault window: saving in Fusion's own storage failed\n" + traceback.format_exc())
        return "Not saved in Fusion (the reason is in the log): save it there yourself."


# Which Fusion document was made for which vault item is remembered in the working folder, so the same revision
# opened again is the same document and Fusion's storage does not fill with copies of one name.
CLOUD_FOLDER = "RouteFab Vault"
_FUSION_DOCS = ".vault-fusion.json"


def _fusion_docs(work):
    try:
        with open(os.path.join(work, _FUSION_DOCS), "r", encoding="utf-8") as f:
            docs = json.load(f)
        return docs if isinstance(docs, dict) else {}
    except Exception:
        return {}


def _fusion_remember(work, key, info):
    docs = _fusion_docs(work)
    if info:
        docs[key] = info
    else:
        docs.pop(key, None)
    try:
        os.makedirs(work, exist_ok=True)
        with open(os.path.join(work, _FUSION_DOCS), "w", encoding="utf-8") as f:
            json.dump(docs, f, indent=1)
    except Exception:
        log("vault window: the list of Fusion documents could not be written\n" + traceback.format_exc())


def pdm_cloud_id(design):
    """{"id", "version"} of the document in Fusion's own storage, or None while it has none (never saved)."""
    try:
        f = design.parentDocument.dataFile
        return {"id": str(f.id), "version": int(f.versionNumber)} if f else None
    except Exception:
        return None


def pdm_cloud_find(doc_id):
    """{"version": the latest one} of a document of Fusion's own storage, or None when it is not there any more."""
    try:
        f = _app.data.findFileById(str(doc_id))
        return {"version": int(f.latestVersionNumber)} if f else None
    except Exception:
        return None


def pdm_cloud_open(doc_id):
    """Opens a document of Fusion's own storage (its latest version); returns its design, None when it did not open."""
    try:
        f = _app.data.findFileById(str(doc_id))
        if not f:
            return None
        if not _app.documents.open(f.latestVersion or f, True):
            return None
        return adsk.fusion.Design.cast(_app.activeProduct)
    except Exception:
        log("vault window: the document of Fusion's own storage did not open\n" + traceback.format_exc())
        return None


def pdm_list(s):
    vault = pdm_vault(s)
    who = lcvault.who_am_i()
    user = who.get("user") or ""
    work = pdm_work_dir(s)
    data = lcvault.list_items(vault, work, who)
    active = None
    a = pdm_active(vault)
    if a:
        record = a["record"]
        owner = (record or {}).get("owner") or {}
        active = {"name": a["name"], "inVault": record is not None, "rev": record["rev"] if record else 0,
                  "openedRev": to_int(_attr(a["design"], "vaultRev"), 0), "owner": owner.get("user") or "",
                  "mine": bool(owner) and owner.get("user") == user,
                  "label": lcvault.label_at(record, record["rev"]) if record else "",
                  "nextLabel": lcvault.next_label(record, False), "nextMajor": lcvault.next_label(record, True) if record else "",
                  "project": (record or {}).get("project") or ""}
    # where this person may put a document, and where a project may be made ("" = outside every project / at the top)
    places = [""] + lcvault.projects(vault)
    return {"ok": True, "vault": vault["dir"], "vaultName": data["name"], "workDir": work, "user": user,
            "roots": data["roots"], "items": data["items"], "active": active,
            "projects": data["projects"], "admin": data["admin"],
            "writeIn": [p for p in places if lcvault.can_write(lcvault.access_of(vault, user, p))],
            "manageIn": [p for p in places if lcvault.can_manage(lcvault.access_of(vault, user, p))]}


def _pdm_record(vault, d):
    name = str(d.get("name") or "")
    record = lcvault.read_item(vault, name)
    if not record:
        raise lcvault.VaultError('"%s" is not in the vault' % name)
    return record


def pdm_open(s, d):
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    files = record.get("files") or {}
    if files.get(lcvault.PLAIN_KIND):
        # a plain file of any kind is not a model: a copy of it is opened by the program Windows has for it
        return pdm_open_file(s, dict(d, kind=lcvault.PLAIN_KIND))
    kind = "f3d" if files.get("f3d") else "step" if files.get("step") else ""
    if not kind:
        raise lcvault.VaultError('"%s" has no model in the vault (no STEP file and no Fusion archive)' % record["name"])
    who, work = lcvault.who_am_i(), pdm_work_dir(s)
    if not d.get("asked"):
        # a file of the working folder that is newer than the vault's is never touched without a word
        newer = lcvault.newer_in_work(vault, record["name"], work, who, kinds=[kind])
        if newer:
            return {"ask": {"kind": "newer", "action": "open", "files": newer,
                            "data": {"name": record["name"], "take": bool(d.get("take")), "fresh": bool(d.get("fresh"))}}}
    if d.get("take") and (record.get("owner") or {}).get("user") != who.get("user"):
        lcvault.take_ownership(vault, record["name"], who, work_dir=work)
    got = lcvault.checkout(vault, record["name"], work, who, kinds=[kind], keep=d.get("keep"), replace=d.get("replace"))["files"]
    if not got:
        raise lcvault.VaultError('the model of "%s" is missing from the vault folder' % record["name"])
    # The same revision opened before is a document Fusion already has: that one is opened, nothing is imported
    # again. "fresh" (the person asked for the vault's file anew) and a kept file of the working folder are imported.
    known = _fusion_docs(work).get(record["key"]) or {}
    design, again, saved = None, "", ""
    if known.get("id") and known.get("rev") == record["rev"] and got[0]["state"] != "kept" and not d.get("fresh"):
        found = pdm_cloud_find(known["id"])
        design = pdm_cloud_open(known["id"]) if found else None
        if design:
            again = " Already in Fusion."
            if not got[0]["writable"] and found.get("version", 0) > (known.get("version") or 0):
                again += " Saved there since: it may differ from the vault's file (menu: Open a fresh copy)."
    if design is None:
        design = pdm_import_document(got[0]["path"], kind)
        if design:
            _set_attr(design, "vaultItem", record["name"])
            _set_attr(design, "vaultRev", record["rev"])
            # saved at once under the name of the item, so Fusion shows it by name and not as "Untitled"
            saved = " " + pdm_cloud_save(design, record["name"], "RouteFab vault %s" % lcvault.label_at(record, record["rev"]))
            info = pdm_cloud_id(design)
            _fusion_remember(work, record["key"], dict(info, rev=record["rev"], name=record["name"]) if info else None)
    # short: the name is in the tree, the rest is in Document information
    text = "Opened %s.%s%s" % (lcvault.label_at(record, record["rev"]), again, saved)
    if got[0]["state"] == "kept" and got[0]["writable"]:
        text += " Your unfinished working copy, not the vault's file."
    elif got[0]["state"] == "kept":
        text += " The working folder's file (newer than the vault's), not the vault's file."
    elif got[0]["state"] == "replaced" and d.get("replace"):
        text += " Replaced by the vault's file, as you said."
    elif got[0]["state"] == "replaced":
        text += " An older changed file of the working folder was replaced."
    if got[0]["writable"]:
        text += " Yours."
    else:
        text += " Read-only."
    return text


def pdm_open_file(s, d):
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    kind = str(d.get("kind") or "")
    if kind not in PDM_FILE_KINDS or not (record.get("files") or {}).get(kind):
        raise lcvault.VaultError('"%s" has no such file in the vault' % record["name"])
    got = lcvault.checkout(vault, record["name"], pdm_work_dir(s), lcvault.who_am_i(), kinds=[kind])["files"]
    if not got:
        raise lcvault.VaultError('that file of "%s" is missing from the vault folder' % record["name"])
    path = got[0]["path"]
    try:
        pdm_start_file(path)
    except OSError:
        # Windows has no program for this kind of file (a STEP on a computer without a viewer): show where the copy is
        pdm_show_in_folder(path)
        return "Windows has no program for %s files: the copy is shown in its folder." % os.path.splitext(path)[1]
    return "Opened a copy: %s" % path


def _pdm_inside(vault, name):
    """Names of everything under an item that the vault holds, each once."""
    seen, out, todo = set(), [], [name]
    while todo:
        record = lcvault.read_item(vault, todo.pop(0))
        for c in (record or {}).get("children") or []:
            child = lcvault.read_item(vault, c.get("name"))
            if child and child["key"] not in seen:
                seen.add(child["key"])
                out.append(child["name"])
                todo.append(child["name"])
    return out


def pdm_take(s, d):
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    who, work = lcvault.who_am_i(), pdm_work_dir(s)
    lcvault.take_ownership(vault, record["name"], who, work_dir=work)
    text = "Yours now."
    if d.get("deep"):
        taken, owned, denied = 0, [], []
        for child in _pdm_inside(vault, record["name"]):
            try:
                lcvault.take_ownership(vault, child, who, work_dir=work)
                taken += 1
            except lcvault.VaultError:
                owner = (lcvault.owner_of(vault, child) or {}).get("user") or ""
                if owner and owner != who.get("user"):
                    owned.append("%s (%s)" % (child, owner))
                else:
                    denied.append(child)
        text += " With %d inside." % taken
        if owned:
            text += " Owned by others: %s." % ", ".join(owned)
        if denied:
            text += " No write access: %s." % ", ".join(denied)
    return text


def pdm_release(s, d):
    """force: an administrator takes the ownership away from a colleague (who is away, say)."""
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    lcvault.release_ownership(vault, record["name"], lcvault.who_am_i(), force=bool(d.get("force")), work_dir=pdm_work_dir(s))
    return "Released. Nothing was checked in."


# ---------------- vault window: what a document has besides its files ----------------
def _pdm_program(cad):
    return {"solidworks": "SolidWorks", "fusion": "Fusion"}.get(str(cad or "").lower(), str(cad or ""))


def pdm_info(s, d):
    """Everything about one document, for the "Document information" of the window."""
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    user = lcvault.who_am_i().get("user") or ""
    access = lcvault.access_of(vault, user, record.get("project") or "")
    if not lcvault.can_read(access):
        raise lcvault.VaultError('%s may not see "%s": %s' % (user, record["name"], access["why"]))
    owner = record.get("owner") or {}
    source = record.get("source") or {}
    history = []
    for h in reversed(record.get("history") or []):
        changed = h.get("changed") or []
        release = str(h.get("cadVersion") or "")
        program = "SolidWorks" if "cad" in changed else "Fusion"   # the release is told by the program that made the revision
        history.append({"rev": h.get("rev"), "label": lcvault.label_at(record, h.get("rev") or 0), "at": h.get("at") or "", "by": h.get("by") or "",
                        "note": h.get("note") or "", "changed": changed, "savedIn": (program + " " + release) if release else ""})
    files = [{"kind": k, "name": f.get("name") or "", "label": lcvault.label_at(record, f.get("rev") or 1), "bytes": f.get("bytes") or 0}
             for k, f in ((k, (record.get("files") or {}).get(k)) for k in lcvault.FILE_KINDS) if f]
    info = {"name": record["name"], "number": record.get("number") or "", "kind": record["item"].get("kind") or "other",
            "project": record.get("project") or "", "rev": record["rev"], "label": lcvault.label_at(record, record["rev"]),
            "owner": owner.get("user") or "", "ownerSince": owner.get("at") or "", "ownerMachine": owner.get("machine") or "",
            "madeWith": (_pdm_program(source.get("cad")) + " " + str(source.get("cadVersion") or "")).strip(),
            "whereUsed": lcvault.where_used(vault, record["name"]), "files": files, "history": history,
            "notes": [{"at": n.get("at") or "", "by": n.get("by") or "", "text": n.get("text") or ""} for n in reversed(record.get("notes") or [])],
            "access": {"level": access["level"], "why": access["why"]}, "children": len(record.get("children") or [])}
    return {"info": info}


def pdm_note(s, d):
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    lcvault.add_note(vault, lcvault.who_am_i().get("user") or "", record["name"], d.get("text"))
    return "Note added."


def pdm_change_project(s, d):
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    project = str(d.get("project") or "")
    lcvault.change_project(vault, lcvault.who_am_i().get("user") or "", record["name"], project)
    now = (lcvault.read_item(vault, record["name"]) or {}).get("project") or ""
    return ('Moved to "%s".' % now) if now else "Moved out of every project."


def pdm_delete(s, d):
    vault = pdm_vault(s)
    record = _pdm_record(vault, d)
    dest = lcvault.delete_item(vault, lcvault.who_am_i().get("user") or "", record["name"])
    return "Deleted. Its folder, with every revision, is kept: %s" % dest


_PDM_MAY = {"none": "may not see %s", "read": "may only open %s", "write": "may open and change %s",
            "manage": "may open and change %s, and manage the projects here"}


def pdm_access(s, d):
    """"Explain access": what this person may do with a document (name) or in a project, and where that comes from."""
    vault = pdm_vault(s)
    user = lcvault.who_am_i().get("user") or ""
    if d.get("name"):
        record = _pdm_record(vault, d)
        what, project = "it", record.get("project") or ""
    else:
        project = lcvault.norm_project(d.get("project"))
        what = "the documents here"
    a = lcvault.access_of(vault, user, project)
    return "You %s: %s." % (_PDM_MAY.get(a["level"], "%s") % what, a["why"])


def pdm_project_add(s, d):
    made = lcvault.add_project(pdm_vault(s), lcvault.who_am_i().get("user") or "", d.get("path"))
    return 'Project "%s" made.' % made


def pdm_project_rename(s, d):
    lcvault.rename_project(pdm_vault(s), lcvault.who_am_i().get("user") or "", d.get("path"), d.get("to"))
    return 'Now "%s"; what was in it went with it.' % lcvault.norm_project(d.get("to"))


def pdm_project_delete(s, d):
    lcvault.delete_project(pdm_vault(s), lcvault.who_am_i().get("user") or "", d.get("path"))
    return 'Project "%s" deleted.' % lcvault.norm_project(d.get("path"))


def pdm_checkin(s, d):
    """The open design becomes the next revision of its item (or a new item)."""
    vault = pdm_vault(s)
    who, work = lcvault.who_am_i(), pdm_work_dir(s)
    a = pdm_active(vault)
    if not a:
        raise lcvault.VaultError("No design is open in Fusion.")
    design, root, record, name = a["design"], a["root"], a["record"], a["name"]
    if record is None and (not name or re.match(r"^(untitled|\(unsaved\))", name, re.IGNORECASE)):
        raise lcvault.VaultError("Give the design a name first (save it, or rename its top component): the vault knows a part by its name.")
    if record is not None:
        owner = record.get("owner")
        if not owner:
            raise lcvault.VaultError('Take ownership of "%s" before checking it in.' % record["name"])
        if owner.get("user") != who.get("user"):
            raise lcvault.VaultError('"%s" is owned by %s since %s' % (record["name"], owner.get("user"), owner.get("at")))
    item_name = record["name"] if record else name
    user = who.get("user") or ""
    # a new document goes into the project the person picked; one the vault holds stays where it is
    project = (record.get("project") or "") if record else lcvault.norm_project(d.get("project"))
    if record is None:
        there = lcvault.access_of(vault, user, project)
        if not lcvault.can_write(there):
            raise lcvault.VaultError("%s may not add documents to %s: %s" % (user, ('the project "%s"' % project) if project else "the vault outside every project", there["why"]))
    elif not d.get("asked"):
        # a flat pattern or a drawing PDF of the working folder that is newer than the vault's is taken only when told
        newer = lcvault.newer_in_work(vault, item_name, work, who, kinds=("dxf", "pdf"))
        if newer:
            return {"ask": {"kind": "take", "action": "checkin", "files": newer,
                            "data": {"note": str(d.get("note") or ""), "keep": bool(d.get("keep")), "major": bool(d.get("major"))}}}
    os.makedirs(work, exist_ok=True)
    base = os.path.join(work, lcvault.dir_of(item_name))
    files = pdm_export_model(design, root, base + ".step", base + ".f3d")
    if not files.get("step"):
        raise lcvault.VaultError("Fusion could not export the model, so nothing was checked in.")
    # the structure as it is in Fusion now; a part of the vault is known under any spelling of its name
    nodes, root_uid = asm_tree(root)
    doc, info = asm_doc(nodes, root_uid, _ro(vault))
    by_id = dict((i["id"], i) for i in doc["items"])
    top = by_id[doc["root"]]
    name_of = lambda iid: str(by_id[iid].get("name") or iid)
    my_key = record["key"] if record else lcvault.key_of(item_name)
    children = [{"name": name_of(c["item"]), "qty": c["qty"]} for c in top.get("children") or [] if lcvault.key_of(name_of(c["item"])) != my_key]
    release = pdm_cad_version()
    source = {"cad": "fusion", "addinVersion": SUITE_VERSION}
    if release:
        source["cadVersion"] = release                # which Fusion the archive of this revision is saved in
    new_entries = []
    for item in doc["items"]:
        if item["id"] == doc["root"] or info[item["id"]]["record"] is not None:
            continue
        data = dict(item)
        kids = data.pop("children", None) or []
        data.pop("id", None)
        data.pop("files", None)
        new_entries.append({"name": name_of(item["id"]), "item": data, "source": source, "project": project,
                            "children": [{"name": name_of(c["item"]), "qty": c["qty"]} for c in kids]})
    note = str(d.get("note") or "").strip()
    if record is not None:
        done = lcvault.checkin_work(vault, item_name, work, who, note=note, keep=bool(d.get("keep")),
                                    children=children if children else None, files=files, take=d.get("take"),
                                    major=bool(d.get("major")), source=source, cad_version=release)
    else:
        data = dict(top)
        for k in ("id", "children", "files"):
            data.pop(k, None)
        data["name"] = item_name
        report = lcvault.checkin(vault, [{"name": item_name, "item": data, "children": children, "files": files, "source": source,
                                          "project": project, "cadVersion": release}], by=user, note=note)
        if report["denied"] or report["locked"]:
            raise lcvault.VaultError('"%s" was not added to the vault: %s may not write there' % (item_name, user))
        done = {"rev": 1, "changed": ["item"] + [k for k in ("step", "f3d") if files.get(k)]}
    inner = lcvault.checkin(vault, new_entries, by=user, note=note or ("new in " + item_name)) if new_entries else {"added": [], "denied": []}
    added = inner["added"]
    _set_attr(design, "vaultItem", item_name)
    _set_attr(design, "vaultRev", done["rev"])
    now = lcvault.read_item(vault, item_name)
    said = lcvault.label_at(now, done["rev"])
    if done.get("unchanged"):
        text = "Nothing changed: still %s." % said
    else:
        label = {"item": "structure", "step": "model", "f3d": "Fusion archive", "dxf": "flat pattern", "pdf": "drawing"}
        text = "Checked in: %s (%s)." % (said, ", ".join(label.get(c, c) for c in done["changed"]))
        text += " " + pdm_cloud_save(design, item_name, "RouteFab vault %s%s" % (said, (": " + note) if note else ""))
        cloud = pdm_cloud_id(design)
        if cloud:                                     # the document of Fusion is this revision now
            _fusion_remember(work, now["key"], dict(cloud, rev=done["rev"], name=item_name))
    if inner["denied"]:
        text += " Not added, no write access: %s." % ", ".join(inner["denied"])
    # DXF / PDF of the working folder that differ from the vault's and were not taken (older, or the person said no)
    left = done.get("left") or []
    older = [l["file"] for l in left if l.get("why") == "older"]
    newer = [l["file"] for l in left if l.get("why") != "older"]
    if older:
        text += " Not taken, older than the vault's: %s." % ", ".join(older)
    if newer:
        text += " Not taken, newer than the vault's: %s." % ", ".join(newer)
    if not files.get("f3d"):
        text += " Only the STEP went in: Fusion wrote no archive."
    if record is not None and record.get("children") and not children:
        text += " Structure left as it is: no components here."
    if added:
        text += " New in the vault: %s." % ", ".join(added)
    if record is not None and not d.get("keep"):
        text += " Released."
    return text


_PDM_ACTIONS = {"list": lambda s, d: "", "open": pdm_open, "openFile": pdm_open_file, "take": pdm_take,
                "release": pdm_release, "checkin": pdm_checkin, "info": pdm_info, "note": pdm_note,
                "changeProject": pdm_change_project, "delete": pdm_delete, "access": pdm_access,
                "projectAdd": pdm_project_add, "projectRename": pdm_project_rename, "projectDelete": pdm_project_delete}


def pdm_dispatch(action, data):
    """One request of the vault window -> the answer as a dict (always with "ok"). After every action the fresh list
    comes back with it, also when the action was refused, so the window never shows an old state."""
    if action == "settings":
        open_settings()
        return {"ok": True, "message": ""}
    fn = _PDM_ACTIONS.get(action)
    if fn is None:
        return {"ok": False, "error": "unknown action: %s" % action}
    s = load_settings()
    message, error, extra = "", "", {}
    try:
        # an action answers with the sentence for the person, or with more: {"info": ...} for a window of its own,
        # {"ask": ...} when the person has to decide something first (then nothing was done yet)
        answer = fn(s, data or {}) or ""
        if isinstance(answer, dict):
            extra = dict(answer)
            message = str(extra.pop("message", "") or "")
        else:
            message = answer
        if action not in ("list", "info"):
            log("vault window: %s %s -> %s" % (action, (data or {}).get("name") or (data or {}).get("path") or "",
                                             "asks first (%s)" % extra["ask"]["kind"] if extra.get("ask") else message))
    except _NoVault as e:
        return {"ok": False, "needSettings": True, "error": str(e)}
    except lcvault.VaultError as e:
        error = str(e)
    except Exception as e:
        log("vault window: %s failed\n%s" % (action, traceback.format_exc()))
        error = "%s did not work: %s. The details are in %s" % (action, e, LOG_PATH)
    try:
        res = pdm_list(s)
    except _NoVault as e:
        return {"ok": False, "needSettings": True, "error": error or str(e)}
    except Exception as e:
        log("vault window: list failed\n%s" % traceback.format_exc())
        res = {"ok": False}
        error = error or "The vault could not be read: %s" % e
    if error:
        res["ok"] = False
        res["error"] = error
    else:
        res["message"] = message
        res.update(extra)
    return res


_HtmlHandlerBase = getattr(adsk.core, "HTMLEventHandler", object)


class VaultHtmlHandler(_HtmlHandlerBase):
    """Requests of the vault page: adsk.fusionSendData(action, json) -> the answer goes back as JSON in returnData."""

    def __init__(self):
        super().__init__()

    def notify(self, args):
        try:
            cast = getattr(getattr(adsk.core, "HTMLEventArgs", None), "cast", None)
            a = cast(args) if cast else args
            action = str(a.action or "")
            if action == "response":               # Fusion's own answer to sendInfoToHTML, not a request of the page
                return
            try:
                data = json.loads(a.data) if a.data else {}
            except ValueError:
                data = {}
            a.returnData = json.dumps(pdm_dispatch(action, data if isinstance(data, dict) else {}))
        except Exception:
            log("vault window: the request failed\n" + traceback.format_exc())


def show_vault_palette():
    """Fusion deletes palettes when the workspace changes, so the panel is made again whenever it is not there."""
    pal = _ui.palettes.itemById(PALETTE_ID)
    if pal:
        pal.isVisible = True
        _dock_vault_palette(pal)
        return pal
    pal = _ui.palettes.add(PALETTE_ID, "RouteFab Vault", "vault.html", True, True, True, 400, 640)
    try:
        pal.setMinimumSize(300, 320)
    except Exception:
        pass
    _dock_vault_palette(pal)
    h = VaultHtmlHandler()
    pal.incomingFromHTML.add(h)
    _handlers.append(h)
    return pal


def _dock_vault_palette(pal):
    """The vault is a panel at the right side of the Fusion window, over its whole height, like the vault pane of
    SolidWorks - not a window that floats over the model. It goes back there whenever the Vault button is pressed."""
    try:
        pal.dockingOption = adsk.core.PaletteDockingOptions.PaletteDockOptionsToVerticalOnly
    except Exception:
        log("vault window: the docking option could not be set\n" + traceback.format_exc())
    try:
        if pal.dockingState != adsk.core.PaletteDockingStates.PaletteDockStateRight:
            pal.dockingState = adsk.core.PaletteDockingStates.PaletteDockStateRight
    except Exception:
        log("vault window: could not be docked at the right side\n" + traceback.format_exc())


class VaultExecuteHandler(adsk.core.CommandEventHandler):
    def notify(self, args):
        try:
            show_vault_palette()
        except Exception:
            log("vault window: could not be shown\n" + traceback.format_exc())
            _ui.messageBox("RouteFab Vault failed:\n" + traceback.format_exc())


class VaultCreatedHandler(adsk.core.CommandCreatedEventHandler):
    def notify(self, args):
        try:
            h = VaultExecuteHandler()
            args.command.execute.add(h)
            _handlers.append(h)
        except Exception:
            _ui.messageBox("RouteFab Vault failed:\n" + traceback.format_exc())


# ---------------- commands ----------------
# ---------------- Odoo product / template picker (same list as the Odoo Connector) ----------------
_pending = {}   # data gathered in commandCreated, used by the execute handler

_SHEET_RE = re.compile(r"(\d+(?:[.,]\d+)?)\s*[xX*]\s*(\d+(?:[.,]\d+)?)\s*[xX*]\s*(\d+(?:[.,]\d+)?)")


def picker_query(s, q, limit=60):
    """Odoo products (with or without BOM) + sheet line, laser work center, DXF flag."""
    domain = []
    if q:
        domain = ["|", ["default_code", "ilike", q], ["name", "ilike", q]]
    prods = odoo_call(s, "product.product", "search_read", {"domain": domain, "fields": ["id", "default_code", "name", "product_tmpl_id"], "limit": limit})
    rows = []
    for p in prods:
        rows.append({"pid": int(p["id"]), "tmpl": m2o_id(p.get("product_tmpl_id")), "code": (p.get("default_code") or "") if p.get("default_code") else "",
                     "name": p.get("name") or "", "bom": False, "sheet": "", "wc": "", "dxf": False})
    rows.sort(key=lambda r: r["code"])
    tmpl_ids = sorted(set(r["tmpl"] for r in rows if r["tmpl"]))
    if not tmpl_ids:
        return rows
    boms = odoo_call(s, "mrp.bom", "search_read", {"domain": [["product_tmpl_id", "in", tmpl_ids]], "fields": ["id", "product_tmpl_id"], "limit": 500})
    bom_ids = [int(b["id"]) for b in boms]
    lines = odoo_call(s, "mrp.bom.line", "search_read", {"domain": [["bom_id", "in", bom_ids]], "fields": ["bom_id", "product_id"], "limit": 5000}) if bom_ids else []
    ops = odoo_call(s, "mrp.routing.workcenter", "search_read", {"domain": [["bom_id", "in", bom_ids]], "fields": ["bom_id", "workcenter_id"], "limit": 5000}) if bom_ids else []
    atts = odoo_call(s, "ir.attachment", "search_read", {"domain": [["res_model", "=", "product.template"], ["res_id", "in", tmpl_ids], ["name", "=ilike", "%.dxf"]], "fields": ["res_id"], "limit": 5000})
    dxf_tmpls = set(int(a["res_id"]) for a in atts)
    for r in rows:
        bom = next((b for b in boms if m2o_id(b.get("product_tmpl_id")) == r["tmpl"]), None)
        if bom:
            r["bom"] = True
            bid = int(bom["id"])
            for l in lines:
                if m2o_id(l.get("bom_id")) == bid and _SHEET_RE.search(m2o_name(l.get("product_id"))):
                    r["sheet"] = m2o_name(l.get("product_id"))
                    break
            op = next((o for o in ops if m2o_id(o.get("bom_id")) == bid and re.search("la[sz]er", m2o_name(o.get("workcenter_id")), re.I)), None) or \
                 next((o for o in ops if m2o_id(o.get("bom_id")) == bid), None)
            if op:
                r["wc"] = m2o_name(op.get("workcenter_id"))
        r["dxf"] = r["tmpl"] in dxf_tmpls
    return rows


def m2o_id(v):
    if isinstance(v, (list, tuple)) and v:
        return int(v[0])
    return int(v) if isinstance(v, int) else 0


def m2o_name(v):
    if isinstance(v, (list, tuple)) and len(v) > 1:
        return str(v[1] or "")
    return ""


def _fill_table(inputs, table, rows, select_pid=0):
    table.clear()
    for i, r in enumerate(rows):
        cells = [r["code"], r["name"], r["sheet"] or ("BOM" if r["bom"] else "-"), "yes" if r["dxf"] else "-"]
        for c, text in enumerate(cells):
            tb = inputs.addTextBoxCommandInput("cell_%d_%d" % (i, c), "", text, 1, True)
            table.addCommandInput(tb, i, c)
        if select_pid and r["pid"] == select_pid:
            table.selectedRow = i
    if rows and table.selectedRow < 0 and len(rows) == 1:
        table.selectedRow = 0


_kept = {}      # the choices of a Send window that was turned down; the window started next shows them once


def show_send_again(inputs, action, mode, files):
    """Fusion closes a command window when its button is pressed. A window that could not be sent is started
    again right after the command, with what was chosen and the product list that was read."""
    q = inputs.itemById("search")
    _kept.clear()
    _kept.update({"number": _pending.get("number"), "pid": _pending.get("pid", 0), "rows": _pending.get("rows") or [],
                  "action": action, "mode": mode, "files": dict(files),
                  "search": (q.value or "").strip() if q else ""})

    def again():
        cd = _ui.commandDefinitions.itemById(CMD_SEND_ID)
        if cd:
            cd.execute()
    run_after_command(again)


class PickerInputChangedHandler(adsk.core.InputChangedEventHandler):
    def notify(self, args):
        try:
            if args.input.id != "search_btn":
                return
            inputs = args.inputs
            q = (inputs.itemById("search").value or "").strip()
            rows = picker_query(_pending["s"], q)
            _pending["rows"] = rows
            _fill_table(inputs, inputs.itemById("products"), rows)
            inputs.itemById("hint").text = "%d products%s" % (len(rows), " (first 60 - narrow the search)" if len(rows) >= 60 else "")
        except Exception:
            _ui.messageBox("RouteFab failed:\n" + traceback.format_exc())


class PickerExecuteHandler(adsk.core.CommandEventHandler):
    def notify(self, args):
        try:
            inputs = args.command.commandInputs
            mode_in = inputs.itemById("mode")
            sel = mode_in.selectedItem.name if mode_in and mode_in.selectedItem else "This is the product"
            mode = "product" if sel.startswith("This is") else ("template" if sel.startswith("Use as") else "new")
            act_in = inputs.itemById("action")
            act = act_in.selectedItem.name if act_in and act_in.selectedItem else ""
            action = "odoo" if act.startswith("Send files") else ("routefab-only" if act.startswith("Send to RouteFab only") else "routefab")
            files = {"dxf": bool(inputs.itemById("f_dxf").value), "step": bool(inputs.itemById("f_step").value), "cad": bool(inputs.itemById("f_cad").value)}
            if action == "odoo" and not any(files.values()):
                err("Tick at least one file to send.")
                show_send_again(inputs, action, mode, files)
                return
            s = _pending["s"]
            s["SEND_MODE"] = action
            if action != "routefab-only":
                s["ATTACH_DXF"], s["ATTACH_STEP"], s["ATTACH_CAD"] = files["dxf"], files["step"], files["cad"]
            try:
                save_settings(s)
            except Exception:
                pass
            if action == "routefab-only":
                # "RouteFab only" in the Send dialog: no product is picked or created, nothing is read from or written
                # to Odoo from here on - the same path as with empty Odoo settings.
                _pending["odoo"] = False
                send_to_odoo(None, _pending)
                return
            pick = {"mode": mode, "pid": 0, "tmpl": 0, "code": "", "action": action, "files": files}
            if mode in ("product", "template"):
                table = inputs.itemById("products")
                row = table.selectedRow if table else -1
                rows = _pending.get("rows") or []
                if row < 0 or row >= len(rows):
                    err("Select a product row, or choose \"New product (no template)\".")
                    show_send_again(inputs, action, mode, files)
                    return
                r = rows[row]
                pick.update({"pid": r["pid"], "tmpl": r["tmpl"], "code": r["code"]})
            send_to_odoo(pick, _pending)
        except Exception:
            _ui.messageBox("RouteFab failed:\n" + traceback.format_exc())


class SendExecuteHandler(adsk.core.CommandEventHandler):
    def notify(self, args):
        try:
            if _pending.get("assembly"):
                send_assembly(_pending["s"], _pending["design"], _pending.get("odoo", True))
            else:
                send_to_odoo(None, _pending if _pending.get("number") else None)
        except Exception:
            _ui.messageBox("RouteFab failed:\n" + traceback.format_exc())


class SendCreatedHandler(adsk.core.CommandCreatedEventHandler):
    def notify(self, args):
        try:
            cmd = args.command
            _pending.clear()
            kept = dict(_kept)
            _kept.clear()
            s = load_settings()
            # An assembly (a design with components, nothing single selected): the whole product goes in one click.
            # No questions here - the product is set up in RouteFab, as with the SolidWorks add-in.
            asm = assembly_design()
            if asm is not None:
                if not routefab_key_set(s):
                    if odoo_blank(s):
                        not_set_up()
                    else:
                        warn("Sending an assembly needs your RouteFab key: RouteFab Settings -> LC_PID and LC_KEY (laser.ucase.eu).")
                        open_settings()
                    return
                _pending.update({"s": s, "design": asm, "assembly": True, "odoo": not odoo_blank(s)})
                h = SendExecuteHandler()
                cmd.execute.add(h)
                _handlers.append(h)
                return
            if odoo_blank(s):
                # RouteFab only (no Odoo settings): no product list, no Part Number question - with no command
                # inputs Fusion runs the execute handler straight away.
                if not routefab_key_set(s):
                    not_set_up()
                    return
                design = get_design()
                if not design:
                    return
                comp, body = find_sheet_metal(design, allow_solid=part_goes_as_product(s))
                if not comp:
                    return
                _pending.update({"s": s, "design": design, "comp": comp, "body": body, "title": clean_title(comp.name),
                                 "number": part_label(comp), "odoo": False})
                h = SendExecuteHandler()
                cmd.execute.add(h)
                _handlers.append(h)
                return
            if not odoo_ready(s):
                return
            design = get_design()
            if not design:
                return
            comp, body = find_sheet_metal(design, allow_solid=part_goes_as_product(s))
            if not comp:
                return
            title = clean_title(comp.name)
            number = component_number(comp)
            if not number:
                return
            if kept.get("number") != number:
                kept = {}               # the choices were made for another part
            pid = 0
            try:
                pid = kept["pid"] if kept else odoo_find_product(s, number)
            except Exception as e:
                err("Odoo error: %s" % e)
                return
            _pending.update({"s": s, "design": design, "comp": comp, "body": body, "title": title, "number": number, "pid": pid})
            # The Send dialog (always): what to do + files + the Odoo product / template list
            cmd.okButtonText = "Send"
            cmd.setDialogMinimumSize(720, 560)
            inputs = cmd.commandInputs
            action = inputs.addRadioButtonGroupCommandInput("action", "What to do")
            last = kept["action"] if kept else OLD_SEND_MODES.get(s.get("SEND_MODE"), s.get("SEND_MODE"))
            ticks = kept["files"] if kept else {"dxf": s.get("ATTACH_DXF", True), "step": s.get("ATTACH_STEP", True), "cad": s.get("ATTACH_CAD", True)}
            action.listItems.add("Send to RouteFab only: nesting, weight and time (no Odoo product, nothing saved to Odoo)", last == "routefab-only")
            action.listItems.add("Send to RouteFab and Odoo: nesting, weight and time; \"Save to Odoo\" there", last not in ("routefab-only", "odoo"))
            action.listItems.add("Send files straight to the Odoo product (no nesting)", last == "odoo")
            inputs.addBoolValueInput("f_dxf", "DXF flat pattern (direct send)", True, "", bool(ticks["dxf"]))
            inputs.addBoolValueInput("f_step", "STEP (direct send)", True, "", bool(ticks["step"]))
            inputs.addBoolValueInput("f_cad", "Fusion archive .f3d (direct send)", True, "", bool(ticks["cad"]))
            head = ("Odoo product \"%s\" found (selected). Confirm it, or pick another row." % number) if pid > 0 else \
                   ("No Odoo product has the Internal Reference \"%s\" (part: %s). Pick the row that IS this part, or a TEMPLATE for a new product." % (number, title))
            inputs.addTextBoxCommandInput("head", "", head, 3, True)
            m = re.search(r"\d{3,}", number)
            query = kept["search"] if kept else (m.group(0) if m else number)
            inputs.addStringValueInput("search", "Search code / name", query)
            inputs.addBoolValueInput("search_btn", "Search", False, "", False)
            table = inputs.addTableCommandInput("products", "Odoo products", 4, "2:6:5:1")
            table.maximumVisibleRows = 12
            rows = kept["rows"] if kept else picker_query(s, query)
            _pending["rows"] = rows
            _fill_table(inputs, table, rows, pid)
            inputs.addTextBoxCommandInput("hint", "", "%d products. Columns: code | product | sheet (raw material) | DXF" % len(rows), 1, True)
            mode = inputs.addRadioButtonGroupCommandInput("mode", "The selected row is")
            # with no product in the list there is no row to pick: "New product" is the choice
            row_is = kept["mode"] if kept else ("product" if rows else "new")
            mode.listItems.add("This is the product (update it; its reference goes into the Part Number)", row_is == "product")
            mode.listItems.add("Use as template (new product; material, thickness and sheet from its BOM)", row_is == "template")
            mode.listItems.add("New product (no template)", row_is == "new")
            h1 = PickerInputChangedHandler()
            cmd.inputChanged.add(h1)
            h2 = PickerExecuteHandler()
            cmd.execute.add(h2)
            _handlers.extend([h1, h2])
        except Exception:
            _ui.messageBox("RouteFab failed:\n" + traceback.format_exc())


SETTINGS_FIELDS = [
    # (key, label, kind) kind: str | secret | bool | num | int
    ("LC_API", "RouteFab API URL", "str"),
    ("LC_PID", "RouteFab contact id (LC_PID)", "int"),
    ("LC_KEY", "RouteFab key (LC_KEY)", "secret"),
    ("ODOO_URL", "Odoo URL", "str"),
    ("ODOO_API_KEY", "Odoo API key", "secret"),
    ("ODOO_DB", "Odoo database (empty = default)", "str"),
    ("TEMPLATE_NUMBER", "Template product number", "str"),
    ("USE_ODOO_SHEET", "Use Odoo BOM sheet line", "bool"),
    ("ATTACH_DXF", "Send dialog default: DXF flat pattern", "bool"),
    ("ATTACH_STEP", "Send dialog default: STEP export", "bool"),
    ("ATTACH_CAD", "Send dialog default: Fusion archive (.f3d)", "bool"),
    ("DEFAULT_GAS", "Default gas (O2 / N2 / air)", "str"),
    ("SHEET_W", "Sheet width mm", "num"),
    ("SHEET_H", "Sheet height mm", "num"),
    ("SHEET_MARGIN", "Sheet margin mm", "num"),
    ("SPACING", "Spacing mm", "num"),
    ("PRICE_PER_KG", "Price per kg EUR", "num"),
    ("QUANTITY", "Quantity", "int"),
    ("OPEN_APP", "Open RouteFab in the browser", "bool"),
    ("SEND_ODOO_FROM_APP", "Save to Odoo from RouteFab app", "bool"),
    ("PDM_VAULT", "Vault folder (where the Vault button keeps parts and assemblies; empty = none)", "str"),
    ("PDM_WORKDIR", "Working folder (copies of the files you open from the vault; empty = Documents\\RouteFab Vault)", "str"),
    ("EXPORT_STEP", "Assembly: send the STEP models too", "bool"),
    ("CHECK_UPDATES", "Tell me when a newer version is available (asks once a day)", "bool"),
]


class SettingsExecuteHandler(adsk.core.CommandEventHandler):
    def notify(self, args):
        try:
            s = load_settings()
            inputs = args.command.commandInputs
            for key, _label, kind in SETTINGS_FIELDS:
                inp = inputs.itemById(key)
                if not inp:
                    continue
                if kind == "bool":
                    s[key] = bool(inp.value)
                elif kind == "secret":
                    v = (inp.value or "").strip()
                    if v:                      # empty = keep the stored key
                        s[key] = v
                elif kind == "num":
                    s[key] = to_float(inp.value, DEFAULTS[key])
                elif kind == "int":
                    s[key] = to_int(inp.value, DEFAULTS[key])
                else:
                    s[key] = (inp.value or "").strip()
            save_settings(s)
            msg("Settings saved to\n%s\nLC_KEY %s, Odoo API key %s" % (SETTINGS_PATH, mask(s["LC_KEY"]), mask(s["ODOO_API_KEY"])))
            after_command(s)
        except Exception:
            _ui.messageBox("RouteFab Settings failed:\n" + traceback.format_exc())


# Folders are picked in a folder window, not only typed: the button after the field opens it. The field stays a text
# field, so a path can still be typed or pasted.
FOLDER_FIELDS = {
    "PDM_VAULT": ("Choose the vault folder...", "Vault folder"),
    "PDM_WORKDIR": ("Choose the working folder...", "Working folder"),
}
PICK = "_pick"


def pick_folder(title, start):
    """The folder window of Fusion. Returns the chosen folder, or None when the window was closed without a choice."""
    dlg = _ui.createFolderDialog()
    dlg.title = title
    if start and os.path.isdir(start):
        dlg.initialDirectory = start
    if dlg.showDialog() != adsk.core.DialogResults.DialogOK:
        return None
    return dlg.folder or None


class SettingsInputChangedHandler(adsk.core.InputChangedEventHandler):
    def notify(self, args):
        try:
            key = args.input.id[:-len(PICK)] if args.input.id.endswith(PICK) else ""
            if key not in FOLDER_FIELDS:
                return
            field = args.inputs.itemById(key)
            if not field:
                return
            chosen = pick_folder(FOLDER_FIELDS[key][1], (field.value or "").strip())
            if chosen:
                field.value = chosen
        except Exception:
            _ui.messageBox("RouteFab Settings failed:\n" + traceback.format_exc())


class SettingsCreatedHandler(adsk.core.CommandCreatedEventHandler):
    def notify(self, args):
        try:
            cmd = args.command
            cmd.okButtonText = "Save"
            inputs = cmd.commandInputs
            s = load_settings()
            inputs.addTextBoxCommandInput("LC_info", "", "Stored in " + SETTINGS_PATH, 2, True)
            for key, label, kind in SETTINGS_FIELDS:
                if key.startswith("PDM_") and not HAS_VAULT:
                    continue   # the vault was left out of the setup
                if kind == "bool":
                    inputs.addBoolValueInput(key, label, True, "", bool(s.get(key)))
                elif kind == "secret":
                    inputs.addStringValueInput(key, label + " [now " + mask(s.get(key)) + "; empty = keep]", "")
                elif kind in ("num", "int"):
                    inputs.addStringValueInput(key, label, num_str(s.get(key, DEFAULTS[key])))
                else:
                    inputs.addStringValueInput(key, label, str(s.get(key) or ""))
                if key in FOLDER_FIELDS:
                    inputs.addBoolValueInput(key + PICK, FOLDER_FIELDS[key][0], False, "", False)
            h = SettingsExecuteHandler()
            cmd.execute.add(h)
            _handlers.append(h)
            hc = SettingsInputChangedHandler()
            cmd.inputChanged.add(hc)
            _handlers.append(hc)
        except Exception:
            _ui.messageBox("RouteFab Settings failed:\n" + traceback.format_exc())


def _add_to_tabs(cmd_defs):
    """Panel 'RouteFab' on the SOLID tab (and SHEET METAL tab when present) of the DESIGN workspace."""
    ws = _ui.workspaces.itemById(WORKSPACE_ID)
    if not ws:
        return
    for tab_id in TAB_IDS:
        tab = ws.toolbarTabs.itemById(tab_id)
        if not tab:
            continue
        panel_id = PANEL_ID if tab_id == TAB_IDS[0] else PANEL_ID + "_" + tab_id
        panel = tab.toolbarPanels.itemById(panel_id)
        if not panel:
            panel = tab.toolbarPanels.add(panel_id, PANEL_NAME)
        for cd in cmd_defs:
            ctrl = panel.controls.itemById(cd.id)
            if not ctrl:
                ctrl = panel.controls.addCommand(cd)
            if ctrl and cd.id == CMD_SEND_ID:
                ctrl.isPromoted = True
                ctrl.isPromotedByDefault = True


def _remove_from_tabs():
    ws = _ui.workspaces.itemById(WORKSPACE_ID)
    if not ws:
        return
    for tab_id in TAB_IDS:
        tab = ws.toolbarTabs.itemById(tab_id)
        if not tab:
            continue
        panel_id = PANEL_ID if tab_id == TAB_IDS[0] else PANEL_ID + "_" + tab_id
        panel = tab.toolbarPanels.itemById(panel_id)
        if not panel:
            continue
        for cid in ALL_CMD_IDS:
            ctrl = panel.controls.itemById(cid)
            if ctrl:
                ctrl.deleteMe()
        panel.deleteMe()


def run(context):
    global _app, _ui
    try:
        _app = adsk.core.Application.get()
        _ui = _app.userInterface
        load_settings()   # creates the JSON with defaults on first run
        start_later()

        defs = _ui.commandDefinitions
        for cid in ALL_CMD_IDS:
            old = defs.itemById(cid)
            if old:
                old.deleteMe()
        send_def = defs.addButtonDefinition(
            CMD_SEND_ID, "Send to RouteFab",
            "RouteFab: export the sheet metal flat pattern DXF, find/create the Odoo product by Part Number "
            "and open RouteFab (or quote silently) - see RouteFab Settings. "
            "Without Odoo settings the flat pattern goes to RouteFab only.", RESOURCES)
        settings_def = defs.addButtonDefinition(
            CMD_SETTINGS_ID, "RouteFab Settings",
            "RouteFab / Odoo credentials, sheet size, spacing, price per kg, modes.", RESOURCES)
        h1 = SendCreatedHandler()
        send_def.commandCreated.add(h1)
        h2 = SettingsCreatedHandler()
        settings_def.commandCreated.add(h2)
        _handlers.extend([h1, h2])
        buttons = [send_def, settings_def]
        if HAS_VAULT:
            vault_def = defs.addButtonDefinition(
                CMD_VAULT_ID, "Vault",
                "RouteFab vault: the list of parts and assemblies in the shared vault folder - open one, take ownership, "
                "check your changes in as the next revision.", RESOURCES)
            h3 = VaultCreatedHandler()
            vault_def.commandCreated.add(h3)
            _handlers.append(h3)
            buttons.insert(1, vault_def)
        _add_to_tabs(buttons)
    except Exception:
        if _ui:
            _ui.messageBox("RouteFab add-in failed to start:\n" + traceback.format_exc())


def stop(context):
    try:
        _remove_from_tabs()
        try:
            pal = _ui.palettes.itemById(PALETTE_ID)
            if pal:
                pal.deleteMe()
        except Exception:
            pass
        defs = _ui.commandDefinitions
        for cid in ALL_CMD_IDS:
            cd = defs.itemById(cid)
            if cd:
                cd.deleteMe()
        try:
            _app.unregisterCustomEvent(LATER_EVENT_ID)
        except Exception:
            pass
        del _handlers[:]
    except Exception:
        if _ui:
            _ui.messageBox("RouteFab add-in failed to stop:\n" + traceback.format_exc())
