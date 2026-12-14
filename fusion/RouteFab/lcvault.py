# -*- coding: utf-8 -*-
"""The vault: a plain folder that holds every part and assembly once, by name, with its data and its files.

It works like SolidWorks Workgroup PDM, with no server and no database - a folder on a shared drive:

    <vault>/vault.json                      index: what is in the vault (name, number, kind, revision, files, owner)
    <vault>/items/<name>/item.json          one part or assembly: data, children, files, owner, history
    <vault>/items/<name>/r001/<name>.step   the files of the revision in which they changed (read-only)

    <working folder>/<file name>            your copies of the files you opened
    <working folder>/.vault-work.json       which revision each copy was made from

Rules:
  - the vault's own files are never edited; a file is opened as a copy in the working folder;
  - the copy is read-only unless you own the item ("take ownership"); one owner at a time;
  - the owner's check-in adds the changed files as the next revision; nothing is ever overwritten or removed.

Pure Python, no Fusion in it. The same rules, on the same files, are implemented in RouteFab pdm/vault.mjs and
pdm/work.mjs (the command line tool); pdm/test/cross.test.mjs checks that the two read each other's folders.
"""
import datetime
import getpass
import hashlib
import json
import os
import re
import shutil
import socket
import stat
import time

VAULT_FORMAT = "cad-vault"
ITEM_FORMAT = "cad-vault-item"
WORK_FORMAT = "cad-vault-work"
VAULT_VERSION = 1
FILE_KINDS = ("step", "dxf", "pdf", "cad", "f3d", "drw", "file")   # "cad" = the original SolidWorks file, "f3d" = the Fusion archive, "drw" = the drawing file, "file" = the one file of a plain file
# A plain file of any kind (a calculation, a specification, a text file) is a document of the vault too: item kind
# "file", its one file of the kind "file". It is held under its whole name, extension and all - "plan.pdf" is another
# document than the part "plan" - and its file keeps the name it has.
PLAIN_KIND = "file"
_KEEPS_EXT = ("cad", "f3d", "drw")                         # these keep the extension they came with
_LOCK_STALE_S = 30.0
_WORK_FILE = ".vault-work.json"
_CAD_EXT = re.compile(r"\.(sldprt|sldasm|slddrw|step|stp|dxf|pdf|f3d|f3z|iges|igs|x_t|x_b|sat)$", re.IGNORECASE)


class VaultError(Exception):
    """Something the user can be told as it is (not owned, owned by someone else, not in the vault...)."""


def who_am_i():
    try:
        user = getpass.getuser()
    except Exception:
        user = ""
    try:
        machine = socket.gethostname()
    except Exception:
        machine = ""
    return {"user": user, "machine": machine}


def now_iso():
    return datetime.datetime.utcnow().strftime("%Y-%m-%dT%H:%M:%S.000Z")


def key_of(name):
    """One key for one part however the CAD system spells it: "101-PLATE.SLDPRT", "101-PLATE v3", "101-PLATE:2"."""
    s = re.sub(r"\s+", " ", str(name or "").strip())
    s = _CAD_EXT.sub("", s).strip()
    s = re.sub(r":\d+$", "", s)
    s = re.sub(r"\s*\(\d+\)$", "", s)
    s = re.sub(r"\s+v\d+$", "", s, flags=re.IGNORECASE).strip()
    return s.lower()


def dir_of(name):
    """A folder name for the item (Windows rules: no reserved characters, no dot or space at the end)."""
    s = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", str(name or "").strip())
    s = re.sub(r"[. ]+$", "", s)[:120]
    return s or "_"


def _sha1_file(path):
    h = hashlib.sha1()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _stable(v):
    """JSON with sorted keys: the same data always gives the same text."""
    if isinstance(v, (list, tuple)):
        return "[" + ",".join(_stable(x) for x in v) + "]"
    if isinstance(v, dict):
        return "{" + ",".join(json.dumps(str(k), ensure_ascii=False) + ":" + _stable(v[k]) for k in sorted(v)) + "}"
    return json.dumps(v, ensure_ascii=False)


def _data_sha1(item, children):
    return hashlib.sha1(_stable({"item": item, "children": children}).encode("utf-8")).hexdigest()


def _read_json(path):
    with open(path, "r", encoding="utf-8-sig") as f:
        return json.load(f)


def _write_json(path, value):
    """Written next to the target and renamed, so a reader on the network never sees half a file."""
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(value, f, indent=1, ensure_ascii=False)
        f.write("\n")
    # The target may be held for a moment by another program - a sync client uploading it, an antivirus reading it.
    # That is everyday life for a folder on a shared or synced disk: wait for it instead of failing half-way.
    give_up = time.time() + WRITE_WAIT_S
    while True:
        try:
            os.replace(tmp, path)
            return
        except PermissionError:
            if time.time() < give_up:
                time.sleep(0.1)
                continue
            try:
                os.remove(tmp)
            except OSError:
                pass
            raise VaultError('"%s" of the vault is held by another program (a sync or antivirus tool?); try again in a moment' % os.path.basename(path))


WRITE_WAIT_S = 5.0


def _set_writable(path, yes):
    if os.path.isfile(path):
        os.chmod(path, (stat.S_IREAD | stat.S_IWRITE) if yes else stat.S_IREAD)


def _rev_dir(rev):
    return "r%03d" % int(rev)


def open_vault(path, create=False, name=""):
    """{"dir", "index"}. Raises VaultError when there is no vault in that folder (unless it is created)."""
    path = str(path or "").strip()
    file = os.path.join(path, "vault.json")
    if not path or not os.path.isfile(file):
        if not create or not path:
            raise VaultError("no vault in %s (vault.json is missing)" % (path or "(no folder set)"))
        os.makedirs(os.path.join(path, "items"), exist_ok=True)
        _write_json(file, {"format": VAULT_FORMAT, "version": VAULT_VERSION, "name": name or "Vault", "updatedAt": "", "items": {}})
    try:
        index = _read_json(file)
    except Exception as e:
        raise VaultError("%s cannot be read (%s)" % (file, e))
    version = index.get("version") if isinstance(index, dict) else None
    if not isinstance(index, dict) or index.get("format") != VAULT_FORMAT or not isinstance(version, int) or version < 1 or version > VAULT_VERSION:
        raise VaultError("%s is not a vault this version can read" % file)
    if not isinstance(index.get("items"), dict):
        index["items"] = {}
    return {"dir": path, "index": index}


def plain_key(name):
    """The key of a plain file: its whole name in lower case."""
    return re.sub(r"\s+", " ", str(name or "").strip()).lower()


def _is_plain_name(vault, file_name):
    entry = vault["index"]["items"].get(plain_key(file_name))
    return isinstance(entry, dict) and entry.get("kind") == PLAIN_KIND


def key_in(vault, name):
    """The key the vault holds a document of that name under: a plain file by its whole name, anything else by key_of."""
    return plain_key(name) if _is_plain_name(vault, name) else key_of(name)


def read_item(vault, name):
    """The item under any spelling of its name, or None."""
    return _read_key(vault, key_in(vault, name))


def _read_key(vault, key):
    entry = vault["index"]["items"].get(key)
    if not isinstance(entry, dict):
        return None
    file = os.path.join(vault["dir"], "items", str(entry.get("dir") or ""), "item.json")
    try:
        rec = _read_json(file)
    except Exception:
        return None
    return rec if isinstance(rec, dict) and isinstance(rec.get("item"), dict) else None


def find_item(vault, name):
    """read_item, and also a library (Toolbox) part that arrives through STEP as "<library file>_<size>": the vault
    knows it by the size."""
    rec = read_item(vault, name)
    if rec is not None:
        return rec
    key, best = key_of(name), ""
    for k in vault["index"]["items"]:
        if key.endswith("_" + k) and len(k) > len(best):
            best = k
    return read_item(vault, best) if best else None


def file_path(vault, record, kind):
    """Full path of the current file of that kind, or "" when the item has none."""
    f = (record or {}).get("files", {}).get(kind)
    if not f:
        return ""
    path = os.path.join(vault["dir"], "items", dir_of(record["name"]), _rev_dir(f["rev"]), f["name"])
    return path if os.path.isfile(path) else ""


class _Lock(object):
    """One writer at a time: vault.lock exists for the length of a write. Inside, the index is read again, so a
    program that opened the vault a while ago does not write an old list back over a newer one."""

    def __init__(self, vault, who=None):
        self.vault, self.who = vault, who or {}
        self.file = os.path.join(vault["dir"], "vault.lock")

    def __enter__(self):
        give_up = time.time() + 10.0
        while True:
            try:
                fd = os.open(self.file, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                with os.fdopen(fd, "w", encoding="utf-8") as f:
                    json.dump({"user": self.who.get("user", ""), "machine": self.who.get("machine", ""), "at": now_iso()}, f)
                break
            except FileExistsError:
                since = None
                try:
                    at = str(_read_json(self.file).get("at") or "")
                    since = datetime.datetime.strptime(at[:19], "%Y-%m-%dT%H:%M:%S")
                except Exception:
                    since = None                    # being written or removed right now
                if since is not None and (datetime.datetime.utcnow() - since).total_seconds() > _LOCK_STALE_S:
                    try:
                        os.remove(self.file)
                    except OSError:
                        pass
                    continue
                if time.time() > give_up:
                    raise VaultError("the vault is busy (another program is writing to it); try again in a moment")
                time.sleep(0.1)
        try:
            fresh = _read_json(os.path.join(self.vault["dir"], "vault.json"))
            self.vault["index"] = fresh if isinstance(fresh.get("items"), dict) else dict(fresh, items={})
        except Exception:
            self.__exit__(None, None, None)
            raise
        return self.vault

    def __exit__(self, *exc):
        try:
            os.remove(self.file)
        except OSError:
            pass
        return False


def _index_entry(record, folder, at):
    entry = {"name": record["name"]}
    if record.get("number"):
        entry["number"] = record["number"]
    entry.update({"kind": record["item"].get("kind") or "other", "rev": record["rev"], "dir": folder,
                  "files": [k for k in FILE_KINDS if record.get("files", {}).get(k)], "children": len(record.get("children") or [])})
    if record.get("owner"):
        entry["owner"] = record["owner"]["user"]
    if record.get("project"):
        entry["project"] = record["project"]
    entry["updatedAt"] = at
    return entry


def _write_index(vault, at):
    vault["index"]["updatedAt"] = at
    _write_json(os.path.join(vault["dir"], "vault.json"), vault["index"])


def checkin(vault, entries, by="", at=None, note=""):
    """Puts parts and assemblies into the vault.
    entries: [{"name", "item", "children": [{"name", "qty"}], "files": {kind: path}, "source"}]
    An item owned by someone other than `by` is left as it is and listed in "locked".
    Returns {"added": [names], "updated": [{"name", "rev", "changed"}], "unchanged": [names], "missing": [...], "locked": [...]}"""
    with _Lock(vault, {"user": by}):
        return _checkin_locked(vault, entries, by, at or now_iso(), note)


def _checkin_locked(vault, entries, by, at, note):
    report = {"added": [], "updated": [], "unchanged": [], "missing": [], "locked": [], "denied": []}
    touched = False
    for e in entries:
        name = str(e.get("name") or "")
        # a plain file is in the vault under its whole name; a part or an assembly under the name without the CAD spelling
        plain = (e.get("item") or {}).get("kind") == PLAIN_KIND
        key = plain_key(name) if plain else key_of(name)
        if not key:
            continue
        folder = dir_of(name)
        item_dir = os.path.join(vault["dir"], "items", folder)
        old = _read_key(vault, key)
        # the folder of another document (a plain file of that very name) is never written into
        if not old and any(k != key and str((v or {}).get("dir") or "").lower() == folder.lower() for k, v in vault["index"]["items"].items()):
            report["missing"].append({"name": name, "kind": "name"})
            continue
        if old and old.get("owner") and old["owner"].get("user") != by:
            report["locked"].append({"name": name, "owner": old["owner"].get("user")})
            continue
        # an item already in the vault stays in its project; a new one goes where the entry says
        project = str(old.get("project") or "") if old else _existing_project(vault, e.get("project"))
        if not can_write(access_of(vault, by, project)):
            report["denied"].append(name)
            continue
        children = [{"key": key_of(c["name"]), "name": c["name"], "qty": c["qty"]}
                    for c in (e.get("children") or []) if key_of(c.get("name")) and c.get("qty", 0) > 0]
        item = dict(e.get("item") or {})
        item.setdefault("name", name)
        for k in ("id", "children", "files"):
            item.pop(k, None)
        changed = []
        # compared against the stored data itself, not the stored hash: the other tool may write numbers differently
        if not old or _data_sha1(old["item"], old.get("children") or []) != _data_sha1(item, children):
            changed.append("item")
        incoming = []
        for kind in FILE_KINDS:
            src = (e.get("files") or {}).get(kind)
            if not src:
                continue
            if not os.path.isfile(src):
                report["missing"].append({"name": name, "kind": kind})
                continue
            digest = _sha1_file(src)
            if old and old.get("files", {}).get(kind, {}).get("sha1") == digest:
                continue
            ext = "." + kind
            if kind in _KEEPS_EXT:
                m = re.search(r"\.[A-Za-z0-9_]+$", src)
                ext = m.group(0) if m else ext
            # a plain file keeps the name it has; a file of a part is named after the part
            file_name = folder if kind == PLAIN_KIND else folder + ext
            # one file of a name in the working folder: the name of a plain file of the vault is not taken twice
            if not plain and _is_plain_name(vault, file_name):
                report["missing"].append({"name": name, "kind": kind})
                continue
            incoming.append({"kind": kind, "src": src, "sha1": digest, "bytes": os.path.getsize(src), "fileName": file_name})
            changed.append(kind)
        if not changed:
            report["unchanged"].append(name)
            continue
        rev = (old["rev"] if old else 0) + 1
        files = dict(old.get("files") or {}) if old else {}
        os.makedirs(os.path.join(item_dir, _rev_dir(rev)) if incoming else item_dir, exist_ok=True)
        for f in incoming:
            dest = os.path.join(item_dir, _rev_dir(rev), f["fileName"])
            shutil.copyfile(f["src"], dest)
            _set_writable(dest, False)
            files[f["kind"]] = {"name": f["fileName"], "rev": rev, "sha1": f["sha1"], "bytes": f["bytes"]}
        # What this add-in does not know about an item - its project, its notes, anything a newer program adds - is kept.
        record = dict(old) if old else {}
        record.pop("number", None)
        record.pop("source", None)
        record.update({"format": ITEM_FORMAT, "version": VAULT_VERSION, "key": key, "name": name})
        if item.get("number"):
            record["number"] = item["number"]
        if project:
            record["project"] = project
        else:
            record.pop("project", None)
        record.update({"rev": rev, "dataSha1": _data_sha1(item, children), "item": item, "children": children, "files": files})
        source = e.get("source") or (old.get("source") if old else None)
        if source:
            record["source"] = source
        entry = {"rev": rev, "at": at, "by": by or "", "note": note or "", "changed": changed}
        if e.get("major") and old:
            entry["major"] = True                   # this revision starts the next letter (A-03 -> B-01)
        if e.get("cadVersion"):
            entry["cadVersion"] = str(e["cadVersion"])   # which release of the CAD program the file of this revision is saved in
        record["history"] = list(old.get("history") or [] if old else []) + [entry]
        _write_json(os.path.join(item_dir, "item.json"), record)
        vault["index"]["items"][key] = _index_entry(record, folder, at)
        if old:
            report["updated"].append({"name": name, "rev": rev, "changed": changed})
        else:
            report["added"].append(name)
        touched = True
    if touched:
        _write_index(vault, at)
    return report


def roots_of(vault):
    """Keys of the items nothing else contains: the finished products."""
    used, asm = set(), []
    for key, entry in vault["index"]["items"].items():
        if not (entry.get("children") or 0) > 0:
            continue
        asm.append(key)
        for c in (read_item(vault, entry.get("name")) or {}).get("children") or []:
            used.add(c.get("key"))
    return sorted(k for k in asm if k not in used)


# ---------------- ownership ----------------
def _must_have(vault, name):
    record = read_item(vault, name)
    if not record:
        raise VaultError('"%s" is not in the vault' % name)
    return record


def _owned_by(record):
    return VaultError('"%s" is owned by %s since %s' % (record["name"], record["owner"].get("user"), record["owner"].get("at")))


def owner_of(vault, name):
    """{"user", "machine", "at"} or None."""
    return (read_item(vault, name) or {}).get("owner") or None


def _write_owner(vault, record, owner, at):
    nxt = dict(record)
    if owner:
        nxt["owner"] = owner
    else:
        nxt.pop("owner", None)
    entry = vault["index"]["items"].get(record["key"]) or {}
    folder = str(entry.get("dir") or dir_of(record["name"]))
    _write_json(os.path.join(vault["dir"], "items", folder, "item.json"), nxt)
    vault["index"]["items"][record["key"]] = _index_entry(nxt, folder, entry.get("updatedAt") or at)
    _write_index(vault, at)


def _set_copies_writable(work_dir, key, yes):
    if not work_dir or not os.path.isdir(work_dir):
        return
    for file_name, e in _read_work(work_dir)["files"].items():
        if e.get("key") == key:
            _set_writable(os.path.join(work_dir, file_name), yes)


def take_ownership(vault, name, who, at=None, work_dir=None):
    """The item becomes yours to change. With work_dir, your copies of its files become writable."""
    at = at or now_iso()
    with _Lock(vault, who):
        record = _must_have(vault, name)
        if record.get("owner") and record["owner"].get("user") != who.get("user"):
            raise _owned_by(record)
        _require_write(vault, who.get("user", ""), record, "take ownership of")
        if not record.get("owner"):
            _write_owner(vault, record, {"user": who.get("user", ""), "machine": who.get("machine", ""), "at": at}, at)
    _set_copies_writable(work_dir, record["key"], True)


def release_ownership(vault, name, who, force=False, work_dir=None, at=None):
    """Gives the ownership back without a check-in. `force` takes it from another owner."""
    at = at or now_iso()
    with _Lock(vault, who):
        record = _must_have(vault, name)
        if record.get("owner") and record["owner"].get("user") != who.get("user") and not force:
            raise _owned_by(record)
        if record.get("owner") and record["owner"].get("user") != who.get("user"):
            _require_admin(vault, who.get("user", ""))   # taking it from someone else
        if record.get("owner"):
            _write_owner(vault, record, None, at)
    _set_copies_writable(work_dir, record["key"], False)


# ---------------- the working folder ----------------
def _read_work(work_dir):
    file = os.path.join(work_dir, _WORK_FILE)
    if os.path.isfile(file):
        try:
            w = _read_json(file)
            if isinstance(w, dict) and w.get("format") == WORK_FORMAT and isinstance(w.get("files"), dict):
                return w
        except Exception:
            pass
    return {"format": WORK_FORMAT, "version": 1, "files": {}}


def _write_work(work_dir, work):
    _write_json(os.path.join(work_dir, _WORK_FILE), work)


def _named(names, file_name):
    return bool(names) and file_name.lower() in [str(n).lower() for n in names]


# The kinds that are exports made from a document, not the document itself. Such a file may lie in the working folder
# without the vault having put it there (people keep their DXF / PDF / STEP next to the model), so a check-in does
# not take it as "the changed working copy" by itself.
EXPORT_KINDS = ("step", "dxf", "pdf")


def _older_than(dest, src):
    """True when the file of the working folder was saved before the vault's file was."""
    return bool(src) and os.path.getmtime(dest) < os.path.getmtime(src)


def checkout(vault, name, work_dir, who, kinds=None, at=None, keep=None, replace=None):
    """Copies the current files of an item into the working folder (the "open" of a PDM).
    A current copy is left alone. A copy changed by the owner is unfinished work and is kept. A copy changed by
    someone who does not own the item is kept when it is not older than the vault's file (a newer file is never
    overwritten without a word) and is overwritten by the vault's file when it is older. No copy is made of what is
    overwritten: the working folder holds one file of a name, the original.
    keep / replace: file names of changed copies that stay / are overwritten whatever the rule says (the person was asked).
    Returns {"files": [{"kind", "path", "state": copied | current | kept | replaced, "writable"}]}"""
    record = _must_have(vault, name)
    access = access_of(vault, who.get("user", ""), record.get("project") or "")
    if not can_read(access):
        raise VaultError('%s may not open "%s": %s' % (who.get("user", ""), record["name"], access["why"]))
    at = at or now_iso()
    mine = bool(record.get("owner")) and record["owner"].get("user") == who.get("user")
    os.makedirs(work_dir, exist_ok=True)
    work = _read_work(work_dir)
    out = []
    for kind in (kinds or FILE_KINDS):
        f = record.get("files", {}).get(kind)
        src = file_path(vault, record, kind)
        if not f or not src:
            continue
        dest = os.path.join(work_dir, f["name"])
        known = work["files"].get(f["name"].lower())
        state = "copied"
        if os.path.isfile(dest):
            digest = _sha1_file(dest)
            if digest == f["sha1"]:
                state = "current"
            elif known and digest == known.get("sha1"):
                state = "copied"                    # untouched, the vault has moved on
            elif _named(keep, f["name"]):
                state = "kept"
            elif _named(replace, f["name"]):
                state = "replaced"
            else:
                state = "kept" if mine or os.path.getmtime(dest) >= os.path.getmtime(src) else "replaced"
        if state in ("copied", "replaced"):
            _set_writable(dest, True)
            shutil.copyfile(src, dest)
        if state != "kept" or not known:
            work["files"][f["name"].lower()] = {"item": record["name"], "key": record["key"], "kind": kind, "rev": f["rev"], "sha1": f["sha1"], "at": at}
        _set_writable(dest, mine)
        out.append({"kind": kind, "path": dest, "state": state, "writable": mine})
    _write_work(work_dir, work)
    return {"files": out}


def work_state(vault, name, work_dir):
    """Per file kind: none (no copy) | current | modified (changed here) | outdated (the vault has a newer one)
    | busy (held by another program, unreadable now).
    A DXF / PDF / STEP that differs from the vault's and was saved before it is outdated too: the vault has the newer one."""
    record = read_item(vault, name)
    work = _read_work(work_dir) if work_dir and os.path.isdir(work_dir) else {"files": {}}
    out = {}
    for kind in FILE_KINDS:
        f = (record or {}).get("files", {}).get(kind)
        dest = os.path.join(work_dir or "", f["name"]) if f else ""
        if not f or not work_dir or not os.path.isfile(dest):
            out[kind] = "none"
            continue
        try:
            digest = _sha1_file(dest)
        except PermissionError:      # said as it is; the rest of the list still shows
            out[kind] = "busy"
            continue
        known = work["files"].get(f["name"].lower())
        if digest == f["sha1"]:
            out[kind] = "current"
        elif known and digest == known.get("sha1"):
            out[kind] = "outdated"
        elif kind in EXPORT_KINDS and _older_than(dest, file_path(vault, record, kind)):
            out[kind] = "outdated"
        else:
            out[kind] = "modified"
    return out


def _worst(states):
    for s in ("busy", "modified", "outdated", "current"):
        if s in states.values():
            return s
    return "none"


def checkin_work(vault, name, work_dir, who, note="", keep=False, at=None, item=None, children=None, files=None, take=None,
                 major=False, source=None, cad_version=""):
    """Puts the owner's changed working copies into the vault as the next revision.
    The document itself (cad, f3d, drw) goes in when it is changed. A DXF / PDF / STEP of the working folder that
    differs from the vault's is not taken when it is older than the vault's file, and a newer one is taken only when
    the person said so (take): the vault never put such files there, they may be anything of that name.
    item / children: new data from the CAD system (else the data stays); files: {kind: path} for files that are not
    copies from the vault (a fresh export); take: file names of DXF / PDF / STEP of the working folder that go in.
    Returns {"rev", "changed"} or {"rev", "unchanged": True}, with "left": [{"kind", "file", "why": older | newer}]
    when DXF / PDF / STEP of the working folder that differ from the vault's were not taken."""
    record = _must_have(vault, name)
    if not record.get("owner"):
        raise VaultError('take ownership of "%s" before checking it in' % record["name"])
    if record["owner"].get("user") != who.get("user"):
        raise _owned_by(record)
    os.makedirs(work_dir, exist_ok=True)
    work = _read_work(work_dir)
    paths = dict(files or {})
    left = []
    for kind in FILE_KINDS:
        f = record.get("files", {}).get(kind)
        if not f or paths.get(kind):
            continue
        dest = os.path.join(work_dir, f["name"])
        if not os.path.isfile(dest):
            continue
        digest = _sha1_file(dest)
        if digest == f["sha1"]:
            continue
        known = work["files"].get(f["name"].lower())
        if kind in EXPORT_KINDS:
            if known and digest == known.get("sha1"):
                continue                            # an untouched copy the vault put there; the vault has moved on
            if not _named(take, f["name"]):
                left.append({"kind": kind, "file": f["name"], "why": "older" if _older_than(dest, file_path(vault, record, kind)) else "newer"})
                continue
        elif known and known.get("rev", 0) < f["rev"]:
            raise VaultError('the working copy of "%s" was made from an older revision (r%s) than the vault now holds (r%s); open it again first'
                             % (record["name"], known.get("rev"), f["rev"]))
        paths[kind] = dest
    at = at or now_iso()
    report = checkin(vault, [{
        "name": record["name"], "item": item if item is not None else record["item"],
        "children": children if children is not None else [{"name": c["name"], "qty": c["qty"]} for c in record.get("children") or []],
        "files": paths, "major": bool(major), "source": source, "cadVersion": cad_version,
    }], by=who.get("user", ""), at=at, note=note)
    now = read_item(vault, record["name"])
    for kind in FILE_KINDS:
        f = now.get("files", {}).get(kind)
        if f and os.path.isfile(os.path.join(work_dir, f["name"])) and not any(l["kind"] == kind for l in left):
            work["files"][f["name"].lower()] = {"item": now["name"], "key": now["key"], "kind": kind, "rev": f["rev"], "sha1": f["sha1"], "at": at}
    _write_work(work_dir, work)
    if not keep:
        release_ownership(vault, record["name"], who, work_dir=work_dir, at=at)
    done = {"rev": report["updated"][0]["rev"], "changed": report["updated"][0]["changed"]} if report["updated"] else {"rev": now["rev"], "unchanged": True}
    if left:
        done["left"] = left
    return done


def list_items(vault, work_dir, who):
    """Everything the vault window shows, in one call: {"name", "roots": [keys], "items": [...]}."""
    fresh = open_vault(vault["dir"])
    vault["index"] = fresh["index"]                 # the caller's own view moves on with the list
    user = (who or {}).get("user") or ""
    items = []
    for key, entry in fresh["index"]["items"].items():
        record = read_item(fresh, entry.get("name"))
        if not record:
            continue
        access = access_of(fresh, user, record.get("project") or "")
        if not can_read(access):
            continue                                # not shown at all, as if it were not there
        owner = record.get("owner") or {}
        files = record.get("files") or {}
        history = record.get("history") or []
        drw = files.get("drw") or {}
        items.append({
            "key": key, "name": record["name"], "number": record.get("number") or "", "kind": record["item"].get("kind") or "other",
            "rev": record["rev"], "files": [k for k in FILE_KINDS if files.get(k)], "children": record.get("children") or [],
            "owner": owner.get("user") or "", "ownerSince": owner.get("at") or "",
            "mine": bool(owner) and owner.get("user") == user,
            "work": _worst(work_state(fresh, record["name"], work_dir)), "updatedAt": entry.get("updatedAt") or "",
            "history": history,
            "project": record.get("project") or "", "access": "write" if can_write(access) else access["level"],
            "label": label_at(record, record["rev"]), "description": _description_of(record),
            "drwFile": drw.get("name") or "", "drwLabel": label_at(record, max(1, int(drw.get("rev") or 0))) if drw else "",
            "revisions": [label_at(record, int(h.get("rev") or 0)) for h in reversed(history)],
            "notes": ["%s  %s:  %s" % (str(n.get("at") or "").replace("T", " ")[:16], n.get("by") or "", n.get("text") or "")
                      for n in reversed(record.get("notes") or [])],
        })
    return {"name": fresh["index"].get("name") or "", "roots": roots_of(fresh), "items": items,
            "projects": [p for p in projects(fresh) if _sees_project(fresh, user, p)], "admin": access_of(fresh, user, "")["admin"]}


# ---------------- projects, and what each person may do in them ----------------
# The vault's administration, the way SolidWorks Workgroup PDM had it. vault.json holds
#     "projects": { "Stands/Holders": { "description": "" }, ... }          paths with "/"
#     "admin": { "users":  { "<name, lower case>": { "name", "fullName", "admin", "groups": [...] } },
#                "groups": [ "Design", ... ],
#                "access": { "<project path, '' = the whole vault>": { "*" | "g:<group>" | "u:<user>": level } } }
# and an item says which project it sits in ("project"). Who is who: the Windows user name. Until the first user is
# added, everyone administers the vault. After that an administrator may do everything; for the others a project
# says none / read / write / manage for the person, for a group or for everyone; a project that says nothing follows
# the project above it; when nothing says anything, a listed user reads and a person who is not listed sees nothing.
#     read    sees and opens          write   also takes ownership, checks in, adds documents, moves them
#     manage  also makes, renames, moves and deletes the projects inside that project
# Users, groups and access are set in the Connector; this module reads them and keeps to them. The same rules, with
# the same words, are in the SolidWorks add-in (VaultAdmin.cs); pdm/test/admin.test.mjs runs both on the same steps.
LEVELS = ("none", "read", "write", "manage")


def _sub(d, key, create=False):
    v = d.get(key) if isinstance(d, dict) else None
    if not isinstance(v, dict):
        v = {}
        if create and isinstance(d, dict):
            d[key] = v
    return v


def _admin_of(vault):
    return _sub(vault["index"], "admin")


def _user_key(name):
    return str(name or "").strip().lower()


def _same(a, b):
    return str(a).lower() == str(b).lower()


def _find(names, wanted):
    """The name as it is spelled in `names`, whatever the case of `wanted`; None when it is not there."""
    return next((n for n in names if _same(n, wanted)), None)


def norm_project(path):
    """"  A \\ b / " -> "A/b"; refuses names Windows or the tree could not show."""
    parts = [re.sub(r"\s+", " ", p.strip()) for p in re.split(r"[/\\]", str(path or ""))]
    parts = [p for p in parts if p]
    for p in parts:
        if re.search(r'[<>:"|?*\x00-\x1f]', p) or len(p) > 80:
            raise VaultError('"%s" cannot be a project name' % p)
    return "/".join(parts)


def parent_project(path):
    path = str(path or "")
    return path[:path.rfind("/")] if "/" in path else ""


def projects(vault):
    """Every project as a path, parents before children, sorted by name."""
    return sorted(_sub(vault["index"], "projects").keys(), key=lambda p: p.upper())


def _existing_project(vault, path):
    """The project as the vault spells it, or "" for none; a project that does not exist is refused."""
    wanted = norm_project(path)
    if not wanted:
        return ""
    found = _find(projects(vault), wanted)
    if found is None:
        raise VaultError('there is no project "%s" in the vault' % wanted)
    return found


def _where(project):
    return "the whole vault" if not project else 'the project "%s"' % project


def _rank(level):
    return LEVELS.index(level) if level in LEVELS else -1


def access_of(vault, user, project):
    """What this person may do in that project, and why: {"level": none | read | write | manage, "admin", "why"}."""
    user = str(user or "")
    admin = _admin_of(vault)
    users = _sub(admin, "users")
    if not users:
        return {"level": "write", "admin": True, "why": "no users are set up in this vault yet, so everyone administers it"}
    me = users.get(_user_key(user))
    me = me if isinstance(me, dict) else None
    if me is not None and me.get("admin") is True:
        return {"level": "write", "admin": True, "why": "%s is an administrator of the vault" % user}
    groups = [str(g) for g in (me or {}).get("groups") or []]
    access = _sub(admin, "access")
    p = str(project or "")
    while True:
        have = _find(access, p)
        entries = access.get(have) if have is not None else None
        if isinstance(entries, dict):
            mine = "u:" + _user_key(user)
            if me is not None and mine in entries:
                return {"level": str(entries[mine]), "admin": False, "why": "set for %s on %s" % (user, _where(p))}
            best, best_group = None, ""
            for g in groups:
                level = str(entries.get("g:" + g) or "")
                if level and (best is None or _rank(level) > _rank(best)):
                    best, best_group = level, g
            if best is not None:
                return {"level": best, "admin": False, "why": 'set for the group "%s" on %s' % (best_group, _where(p))}
            if me is not None and "*" in entries:
                return {"level": str(entries["*"]), "admin": False, "why": "set for everyone on %s" % _where(p)}
        if not p:
            break
        p = parent_project(p)
    if me is None:
        return {"level": "none", "admin": False, "why": "%s is not a user of this vault (an administrator adds users in the Connector)" % user}
    return {"level": "read", "admin": False, "why": "nothing is set for %s here, and a user reads by default" % user}


def can_read(access):
    return access["level"] != "none"


def can_write(access):
    return access["level"] in ("write", "manage")


def can_manage(access):
    """May make, rename, move and delete the projects inside that one (a project manager, or an administrator)."""
    return bool(access["admin"]) or access["level"] == "manage"


def _sees_project(vault, user, project):
    """A project shows in the tree when the person may read it or something inside it."""
    if can_read(access_of(vault, user, project)):
        return True
    return any(p.lower().startswith(project.lower() + "/") and can_read(access_of(vault, user, p)) for p in projects(vault))


def _require_admin(vault, by):
    if not access_of(vault, by, "")["admin"]:
        raise VaultError("only an administrator of the vault can do that (%s is not one)" % by)


def _require_manage(vault, by, parent):
    a = access_of(vault, by, parent)
    if not can_manage(a):
        raise VaultError('%s may not make or change projects in %s: %s (that takes "manage" there, or an administrator)' % (by, _where(parent), a["why"]))


def _require_write(vault, user, record, what):
    a = access_of(vault, user, record.get("project") or "")
    if not can_write(a):
        raise VaultError('%s may not %s "%s": %s' % (user, what, record["name"], a["why"]))


def _write_record(vault, record, at):
    entry = vault["index"]["items"].get(record["key"]) or {}
    folder = str(entry.get("dir") or dir_of(record["name"]))
    _write_json(os.path.join(vault["dir"], "items", folder, "item.json"), record)
    vault["index"]["items"][record["key"]] = _index_entry(record, folder, entry.get("updatedAt") or at)
    _write_index(vault, at)


def add_project(vault, by, path, description=""):
    """Makes the project (and the projects above it that are missing). Needs "manage" in the project it goes into
    (the whole vault for a top project), or an administrator. Returns the project as the vault spells it."""
    wanted = norm_project(path)
    if not wanted:
        raise VaultError("a project needs a name")
    with _Lock(vault, {"user": by}):
        have_all = _sub(vault["index"], "projects", True)
        made, walk = "", ""
        for part in wanted.split("/"):
            nxt = part if not walk else walk + "/" + part
            have = _find(have_all, nxt)
            if have is None:
                if not made:                        # asked once, where the first new project goes
                    _require_manage(vault, by, walk)
                have_all[nxt] = {"description": ""}
                have = made = nxt
            walk = have
        if not made and not description:
            raise VaultError('the project "%s" is there already' % walk)
        if not made:
            _require_manage(vault, by, parent_project(walk))
        if description:
            have_all[walk]["description"] = description
        _write_index(vault, now_iso())
        return walk


def rename_project(vault, by, old_path, new_path):
    """A new name or a new place for a project; its sub-projects, documents and access settings follow."""
    target = norm_project(new_path)
    if not target:
        raise VaultError("a project needs a name")
    with _Lock(vault, {"user": by}):
        old = _existing_project(vault, old_path)
        if not old:
            raise VaultError("pick a project")
        _require_manage(vault, by, parent_project(old))
        if not _same(parent_project(target), parent_project(old)):
            _require_manage(vault, by, parent_project(target))
        if target.lower().startswith(old.lower() + "/"):
            raise VaultError("a project cannot be moved into itself")
        have_all = _sub(vault["index"], "projects", True)
        if any(_same(p, target) and not _same(p, old) for p in have_all):
            raise VaultError('the project "%s" is there already' % target)
        parent = parent_project(target)
        if parent and _find(have_all, parent) is None:
            raise VaultError('there is no project "%s" to put it in' % parent)
        moved = lambda p: target if len(p) == len(old) else target + p[len(old):]
        inside = lambda p: _same(p, old) or str(p).lower().startswith(old.lower() + "/")
        for p in [p for p in have_all if inside(p)]:
            have_all[moved(p)] = have_all.pop(p)
        access = _sub(_admin_of(vault), "access")
        for p in [p for p in access if inside(p)]:
            access[moved(p)] = access.pop(p)
        at = now_iso()
        for key, entry in list(vault["index"]["items"].items()):
            if not inside(entry.get("project") or ""):
                continue
            record = read_item(vault, entry.get("name"))
            if not record:
                continue
            record["project"] = moved(record.get("project") or "")
            folder = str(entry.get("dir") or "")
            _write_json(os.path.join(vault["dir"], "items", folder, "item.json"), record)
            vault["index"]["items"][key] = _index_entry(record, folder, entry.get("updatedAt") or "")
        _write_index(vault, at)


def delete_project(vault, by, path):
    """Only an empty project can go: no documents, no projects inside."""
    with _Lock(vault, {"user": by}):
        old = _existing_project(vault, path)
        if not old:
            raise VaultError("pick a project")
        _require_manage(vault, by, parent_project(old))
        have_all = _sub(vault["index"], "projects", True)
        if any(p.lower().startswith(old.lower() + "/") for p in have_all):
            raise VaultError('"%s" has projects inside; delete or move them first' % old)
        docs = sum(1 for e in vault["index"]["items"].values() if _same(e.get("project") or "", old))
        if docs:
            raise VaultError('"%s" holds %d document%s; move them to another project first' % (old, docs, "" if docs == 1 else "s"))
        have_all.pop(old, None)
        _sub(_admin_of(vault), "access").pop(old, None)
        _write_index(vault, now_iso())


def change_project(vault, by, name, project):
    """Moves a document to another project ("" = out of every project). Needs write in both."""
    with _Lock(vault, {"user": by}):
        record = _must_have(vault, name)
        target = _existing_project(vault, project)
        if record.get("owner") and record["owner"].get("user") != by:
            raise _owned_by(record)
        _require_write(vault, by, record, "move")
        there = access_of(vault, by, target)
        if not can_write(there):
            raise VaultError("%s may not put documents into %s: %s" % (by, _where(target), there["why"]))
        if target:
            record["project"] = target
        else:
            record.pop("project", None)
        _write_record(vault, record, now_iso())


# ---------------- revisions as people read them ----------------
def label_at(record, rev):
    """A-01, A-02 ... and, when a revision was marked as the next letter, B-01. Counted from the history."""
    major = minor = 0
    for h in (record or {}).get("history") or []:
        if int(h.get("rev") or 0) > int(rev):
            break
        if h.get("major") is True and minor > 0:
            major, minor = major + 1, 1
        else:
            minor += 1
    minor = minor or 1
    letter = chr(ord("A") + major) if major < 26 else "Z%d" % (major - 25)
    return "%s-%02d" % (letter, minor)


def next_label(record, major=False):
    """What the next check-in would be called: the next number, or the next letter."""
    if not record:
        return "A-01"
    entry = {"rev": record["rev"] + 1}
    if major:
        entry["major"] = True
    return label_at(dict(record, history=list(record.get("history") or []) + [entry]), record["rev"] + 1)


def file_at_revision(vault, record, kind, rev):
    """The file of that kind as it was at a revision (for looking at an older one), or ""."""
    f = (record or {}).get("files", {}).get(kind)
    if not f:
        return ""
    folder = os.path.join(vault["dir"], "items", dir_of(record["name"]))
    for r in range(min(int(rev), int(f["rev"])), 0, -1):
        path = os.path.join(folder, _rev_dir(r), f["name"])
        if os.path.isfile(path):
            return path
    return ""


def _description_of(record):
    item = record.get("item") or {}
    if item.get("description"):
        return str(item["description"])
    props = _sub(item, "properties")
    for k in ("Description", "Aprašymas", "Pavadinimas", "Title"):
        have = _find(props, k)
        if have is not None and str(props[have] or "") != "":
            return str(props[have])
    return ""


# ---------------- notes, where used, delete ----------------
def add_note(vault, by, name, text):
    """A note on a document: who, when, what. No new revision. Anyone who may read the document may add one."""
    text = str(text or "").strip()
    if not text:
        raise VaultError("the note is empty")
    with _Lock(vault, {"user": by}):
        record = _must_have(vault, name)
        a = access_of(vault, by, record.get("project") or "")
        if not can_read(a):
            raise VaultError('%s may not see "%s": %s' % (by, record["name"], a["why"]))
        at = now_iso()
        record["notes"] = list(record.get("notes") or []) + [{"at": at, "by": by or "", "text": text}]
        _write_record(vault, record, at)


def where_used(vault, name):
    """Names of the assemblies that hold this document directly."""
    key, used = key_of(name), []
    for entry in vault["index"]["items"].values():
        if not (entry.get("children") or 0) > 0:
            continue
        parent = read_item(vault, entry.get("name"))
        if parent and any(c.get("key") == key for c in parent.get("children") or []):
            used.append(parent["name"])
    return sorted(used, key=lambda n: n.upper())


def _stamp(iso):
    return re.sub(r"[-:]", "", str(iso or "")).replace("T", "-")[:15]


def delete_item(vault, by, name):
    """Takes a document out of the vault. Nothing is destroyed: its folder, with every revision, moves to
    <vault>/deleted/. Administrators only; refused while an assembly in the vault still holds it.
    Returns where the folder went."""
    with _Lock(vault, {"user": by}):
        _require_admin(vault, by)
        record = _must_have(vault, name)
        if record.get("owner") and record["owner"].get("user") != by:
            raise _owned_by(record)
        used = where_used(vault, name)
        if used:
            raise VaultError('"%s" is used in %s%s; it stays while they hold it'
                             % (record["name"], ", ".join(used[:5]), " and %d more" % (len(used) - 5) if len(used) > 5 else ""))
        key = record["key"]
        folder = str((vault["index"]["items"].get(key) or {}).get("dir") or dir_of(record["name"]))
        at = now_iso()
        bin_dir = os.path.join(vault["dir"], "deleted")
        os.makedirs(bin_dir, exist_ok=True)
        dest = os.path.join(bin_dir, folder + " " + _stamp(at))
        os.rename(os.path.join(vault["dir"], "items", folder), dest)
        vault["index"]["items"].pop(key, None)
        _write_index(vault, at)
        return dest


# ---------------- what "open" has to ask about first ----------------
def newer_in_work(vault, name, work_dir, who, kinds=None):
    """Files of the working folder that are not the vault's (changed here, or never put here by the vault) and are
    not older than the vault's file - the vault is the older one. A copy the vault itself put there is never listed,
    whatever revision it is of; neither is a changed file that is older than the vault's (the vault's file simply
    replaces it). Each: {"name", "kind", "file", "path", "label", "workAt", "vaultAt", "mine", "known"}."""
    out = []
    record = read_item(vault, name)
    if not record or not work_dir or not os.path.isdir(work_dir):
        return out
    work = _read_work(work_dir)
    mine = bool(record.get("owner")) and record["owner"].get("user") == (who or {}).get("user")
    for kind in (kinds or FILE_KINDS):
        f = record.get("files", {}).get(kind)
        src = file_path(vault, record, kind)
        if not f or not src:
            continue
        dest = os.path.join(work_dir, f["name"])
        if not os.path.isfile(dest):
            continue
        try:
            digest = _sha1_file(dest)
        except PermissionError:
            continue                                # held by another program right now: nothing can be said of it
        known = work["files"].get(f["name"].lower())
        if digest == f["sha1"] or (known and digest == known.get("sha1")):
            continue
        here, there = os.path.getmtime(dest), os.path.getmtime(src)
        if here < there:
            continue
        when = lambda t: datetime.datetime.utcfromtimestamp(t).strftime("%Y-%m-%dT%H:%M:%S.%f")[:23] + "Z"
        out.append({"name": record["name"], "kind": kind, "file": f["name"], "path": dest, "label": label_at(record, f["rev"]),
                    "workAt": when(here), "vaultAt": when(there), "mine": mine, "known": bool(known)})
    return out
