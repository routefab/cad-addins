// The vault: a plain folder that holds every part and assembly once, by name, with its data and its files.
// It works like SolidWorks Workgroup PDM, with no server and no database - a folder on a shared drive:
//
//   <vault>\vault.json                      index: what is in the vault (name, number, kind, revision, files, owner)
//   <vault>\items\<name>\item.json          one part or assembly: data, children, files, owner, history
//   <vault>\items\<name>\r001\<name>.step   the files of the revision in which they changed (read-only)
//   <working folder>\<file name>            your copies of the files you opened
//   <working folder>\.vault-work.json       which revision each copy was made from
//   <working folder>\.vault-hashes.json     the digests of the copies, remembered (this program's own; may be deleted)
//
// Rules: the vault's own files are never edited - a file is opened as a copy in the working folder; the copy is
// read-only unless you own the item ("take ownership"), one owner at a time; the owner's check-in adds the changed
// files as the next revision; nothing is ever overwritten or removed.
//
// No SolidWorks types here. The same rules, on the same files, are implemented in RouteFab pdm/vault.mjs + work.mjs
// (command line tool) and fusion/RouteFab/lcvault.py (Fusion add-in); pdm/test/cross.test.mjs checks that they read
// each other's folders.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace RouteFab.SolidWorks
{
    /// <summary>Something the user can be told as it is (not owned, owned by someone else, not in the vault...).</summary>
    public class VaultException : Exception
    {
        public VaultException(string message) : base(message) { }
    }

    public sealed class VaultRef
    {
        public string Dir;
        public Dictionary<string, object> Index;
        public Dictionary<string, object> Items { get { return Vault.D(Index["items"]); } }
    }

    public sealed class VaultEntry
    {
        public string Name = "";
        public Dictionary<string, object> Item = new Dictionary<string, object>();
        public List<KeyValuePair<string, double>> Children = new List<KeyValuePair<string, double>>();   // name, quantity
        public Dictionary<string, string> Files = new Dictionary<string, string>();                    // kind -> path
        public Dictionary<string, object> Source;
        /// <summary>The project a NEW item goes into ("A/B"); null or "" = none. An item already in the vault stays where it is.</summary>
        public string Project;
        /// <summary>This revision starts the next letter (A-03 -> B-01) instead of the next number (A-04).</summary>
        public bool Major;
        /// <summary>The release of the CAD program the CAD file is saved in ("2016"); "" = not known. Kept with the revision.</summary>
        public string CadVersion = "";
    }

    public sealed class VaultReport
    {
        public List<string> Added = new List<string>(), Unchanged = new List<string>(), Missing = new List<string>(), Locked = new List<string>();
        /// <summary>Left as they are: the person may not write to the project.</summary>
        public List<string> Denied = new List<string>();
        public List<KeyValuePair<string, int>> Updated = new List<KeyValuePair<string, int>>();        // name, new revision
        public Dictionary<string, List<string>> Changed = new Dictionary<string, List<string>>();     // name -> what changed
    }

    public sealed class VaultCopy
    {
        public string Kind, Path, State;     // State: copied | current | kept | replaced
        public bool Writable;
    }

    /// <summary>What became of the exports of a send in the working folder (Vault.PlaceExports).</summary>
    public sealed class VaultPlaced
    {
        /// <summary>File names written into the working folder: new there, or over the older file of that name.</summary>
        public List<string> Placed = new List<string>();
        /// <summary>File names left as they are: a file of that name lies there, no send wrote it, it is no copy
        /// from the vault, and it is newer than the export.</summary>
        public List<string> Kept = new List<string>();
        /// <summary>File names that could not be written (held by another program).</summary>
        public List<string> Failed = new List<string>();
        /// <summary>Exports of the very model the working folder (or the vault) already has the export of: nothing was written.</summary>
        public int Same;
        /// <summary>Documents whose exports were not placed: the vault does not hold them and their own file is not in the working folder.</summary>
        public List<string> Elsewhere = new List<string>();
    }

    /// <summary>An export a send wrote into the working folder, still as the send wrote it (Vault.SentExports).</summary>
    public sealed class VaultSent { public string Name, Kind, File, Path, Sha1, Sig; }

    /// <summary>A DXF / PDF / STEP of the working folder that differs from the vault's and was not taken at a check-in.</summary>
    public sealed class VaultLeft { public string Kind, File; public string Why;   /* older | newer (than the vault's file) */ }

    /// <summary>A file of the working folder that is not the vault's and was saved later than the vault's file.</summary>
    public sealed class VaultNewer
    {
        public string Name, Kind, File, Path;
        /// <summary>The revision of the vault's file ("A-03").</summary>
        public string Label;
        public DateTime WorkAt, VaultAt;   // UTC
        /// <summary>The document is owned by the person who asks: the file is their unfinished work.</summary>
        public bool Mine;
        /// <summary>The vault put a file of this name here before (and it was changed since); false = the file was in
        /// the folder without the vault's doing.</summary>
        public bool Known;
    }

    public sealed class VaultRow
    {
        public string Key, Name, Number, Kind, Owner, OwnerSince, Work, UpdatedAt;
        public int Rev;
        public bool Mine;
        /// <summary>Project path ("A/B", "" = none), the revision as people read it ("A-02"), what this person may do (read | write).</summary>
        public string Project = "", Label = "", Access = "write", Description = "";
        /// <summary>The revision the drawing was last changed in (A-03), "" when there is no drawing.</summary>
        public string DrwLabel = "";
        /// <summary>File names of the CAD file and of its drawing in the vault ("" = none).</summary>
        public string CadFile = "", DrwFile = "";
        /// <summary>The release year the newest CAD file is saved in ("2016"); "" = the vault was not told.</summary>
        public string CadYear = "";
        /// <summary>The newest CAD file of the document in the vault, with its folder ("" = none).</summary>
        public string CadPath = "";
        /// <summary>Every revision, newest first: number and label.</summary>
        public List<KeyValuePair<int, string>> Revisions = new List<KeyValuePair<int, string>>();
        public List<string> Notes = new List<string>();                                                 // newest first, ready to show
        public List<string> Files = new List<string>();
        public List<KeyValuePair<string, double>> Children = new List<KeyValuePair<string, double>>();   // child key, quantity
        public Dictionary<string, string> ChildNames = new Dictionary<string, string>();                 // child key -> name
        public List<string> History = new List<string>();                                               // newest first, ready to show
    }

    public sealed class VaultList
    {
        public string Name = "";
        public List<string> Roots = new List<string>();
        public List<VaultRow> Items = new List<VaultRow>();
        /// <summary>The projects this person may see, as paths ("A", "A/B"), sorted.</summary>
        public List<string> Projects = new List<string>();
        public bool Admin;
    }

    public static partial class Vault
    {
        public const string VaultFormat = "cad-vault", ItemFormat = "cad-vault-item", WorkFormat = "cad-vault-work";
        public const int Version = 1;
        /// <summary>"cad" = the original SolidWorks file, "f3d" = the Fusion archive.</summary>
        /// "drw" = the original drawing file (.SLDDRW) of the part or assembly.
        /// "file" = the one file of a document that is a plain file of any kind (see VaultAttach.cs).
        public static readonly string[] FileKinds = { "step", "dxf", "pdf", "cad", "f3d", "drw", "file" };
        /// <summary>The kinds that are exports made from a document, not the document itself. Such a file may lie in
        /// the working folder without the vault having put it there (people keep their DXF / PDF / STEP next to the
        /// model), so a check-in does not take it as "the changed working copy" by itself.</summary>
        public static readonly string[] ExportKinds = { "step", "dxf", "pdf" };
        /// <summary>True when the file of the working folder was saved before the vault's file was.</summary>
        static bool OlderThan(string dest, string src) { return src != "" && File.GetLastWriteTimeUtc(dest) < File.GetLastWriteTimeUtc(src); }
        static readonly string[] KeepsExt = { "cad", "f3d", "drw" };
        const double LockStaleSeconds = 30;
        const string WorkFile = ".vault-work.json";
        static readonly Regex CadExt = new Regex(@"\.(sldprt|sldasm|slddrw|step|stp|dxf|pdf|f3d|f3z|iges|igs|x_t|x_b|sat)$", RegexOptions.IgnoreCase);

        // ---------------- small helpers ----------------
        public static Dictionary<string, object> D(object o) { return o as Dictionary<string, object>; }
        public static string S(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }
        public static int I(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }
        public static double N(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }
        public static List<object> A(Dictionary<string, object> d, string key)
        {
            object v;
            var list = new List<object>();
            if (d == null || !d.TryGetValue(key, out v) || v == null || v is string) return list;
            var e = v as IEnumerable;
            if (e != null) foreach (var x in e) list.Add(x);
            return list;
        }
        static JavaScriptSerializer Ser() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 100 }; }
        static Dictionary<string, object> ReadJson(string path)
        {
            return D(Ser().DeserializeObject(File.ReadAllText(path, Encoding.UTF8).TrimStart('﻿')));
        }
        /// <summary>Written next to the target and swapped in, so a reader on the network never sees half a file.</summary>
        static void WriteJson(string path, object value)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Ser().Serialize(value) + "\n", new UTF8Encoding(false));
            // The target may be held for a moment by another program - a sync client uploading it, an antivirus reading
            // it. That is everyday life for a folder on a shared or synced disk: wait for it instead of failing half-way.
            DateTime giveUp = DateTime.UtcNow.AddMilliseconds(WriteWaitMs);
            for (;;)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                    return;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                    if (DateTime.UtcNow < giveUp) { Thread.Sleep(100); continue; }
                    try { File.Delete(tmp); } catch { }
                    throw new VaultException("\"" + Path.GetFileName(path) + "\" of the vault is held by another program (a sync or antivirus tool?); try again in a moment");
                }
            }
        }
        /// <summary>How long a write waits for a file another program holds.</summary>
        const int WriteWaitMs = 5000;
        public static string NowIso() { return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "Z"; }
        static string Sha1File(string path)
        {
            // Shared with writers too: the CAD program has the working copy open for writing while we look at it
            // (File.OpenRead would refuse exactly then).
            using (var sha = SHA1.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
        }
        static string Sha1Text(string text)
        {
            using (var sha = SHA1.Create()) return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2")));
        }
        /// <summary>JSON with sorted keys: the same data always gives the same text.</summary>
        static string Stable(object v)
        {
            if (v == null) return "null";
            var d = v as Dictionary<string, object>;
            if (d != null) return "{" + string.Join(",", d.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => Ser().Serialize(k) + ":" + Stable(d[k]))) + "}";
            if (v is string) return Ser().Serialize(v);
            var e = v as IEnumerable;
            if (e != null) return "[" + string.Join(",", e.Cast<object>().Select(Stable)) + "]";
            if (v is bool) return (bool)v ? "true" : "false";
            // 2, 2.0 and 2.00 are one number, however the tool that wrote the file spelled it
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture); } catch { return Ser().Serialize(v); }
        }
        static string DataSha1(object item, object children)
        {
            return Sha1Text(Stable(new Dictionary<string, object> { { "item", item }, { "children", children } }));
        }
        static void SetWritable(string path, bool yes)
        {
            if (!File.Exists(path)) return;
            var a = File.GetAttributes(path);
            File.SetAttributes(path, yes ? a & ~FileAttributes.ReadOnly : a | FileAttributes.ReadOnly);
        }
        static void CopyOver(string src, string dest)
        {
            SetWritable(dest, true);
            File.Copy(src, dest, true);
        }
        static string RevDir(int rev) { return "r" + rev.ToString("000", CultureInfo.InvariantCulture); }

        // ---------------- names ----------------
        /// <summary>One key for one part however the CAD system spells it: "101-PLATE.SLDPRT", "101-PLATE v3", "101-PLATE:2".</summary>
        public static string KeyOf(string name)
        {
            string s = Regex.Replace((name ?? "").Trim(), @"\s+", " ");
            s = CadExt.Replace(s, "").Trim();
            s = Regex.Replace(s, @":\d+$", "");
            s = Regex.Replace(s, @"\s*\(\d+\)$", "");
            s = Regex.Replace(s, @"\s+v\d+$", "", RegexOptions.IgnoreCase).Trim();
            return s.ToLowerInvariant();
        }

        // A plain file of any kind (VaultAttach.cs) is a document too, held under its whole name, extension and all:
        // "plan.pdf" is another document than the part "plan".
        /// <summary>The kind of a document that is a plain file, and the kind of its one file.</summary>
        public const string PlainKind = "file";

        /// <summary>The key of a plain file: its whole name in lower case ("Plan.PDF" -> "plan.pdf").</summary>
        public static string PlainKey(string name) { return Regex.Replace((name ?? "").Trim(), @"\s+", " ").ToLowerInvariant(); }

        /// <summary>Is a plain file of that name in the vault?</summary>
        static bool IsPlainName(VaultRef vault, string fileName)
        {
            object e;
            return vault.Items.TryGetValue(PlainKey(fileName), out e) && S(D(e), "kind") == PlainKind;
        }

        /// <summary>The key the vault holds a document of that name under: a plain file by its whole name, a part or
        /// an assembly by the name without its CAD spelling.</summary>
        public static string KeyIn(VaultRef vault, string name) { return IsPlainName(vault, name) ? PlainKey(name) : KeyOf(name); }

        /// <summary>A folder name for the item (Windows rules: no reserved characters, no dot or space at the end).</summary>
        public static string DirOf(string name)
        {
            string s = Regex.Replace((name ?? "").Trim(), "[<>:\"/\\\\|?*\\x00-\\x1f]", "_");
            s = Regex.Replace(s, @"[. ]+$", "");
            if (s.Length > 120) s = s.Substring(0, 120);
            return s == "" ? "_" : s;
        }

        // ---------------- reading ----------------
        public static VaultRef Open(string path, bool create = false, string name = "")
        {
            path = (path ?? "").Trim();
            string file = path == "" ? "" : Path.Combine(path, "vault.json");
            if (path == "" || !File.Exists(file))
            {
                if (!create || path == "") throw new VaultException("no vault in " + (path == "" ? "(no folder set)" : path) + " (vault.json is missing)");
                Directory.CreateDirectory(Path.Combine(path, "items"));
                WriteJson(file, new Dictionary<string, object> { { "format", VaultFormat }, { "version", Version }, { "name", name == "" ? "Vault" : name }, { "updatedAt", "" }, { "items", new Dictionary<string, object>() } });
            }
            Dictionary<string, object> index;
            try { index = ReadJson(file); }
            catch (Exception ex) { throw new VaultException(file + " cannot be read (" + ex.Message + ")"); }
            int version = I(index, "version");
            if (index == null || S(index, "format") != VaultFormat || version < 1 || version > Version) throw new VaultException(file + " is not a vault this version can read");
            if (D(index.ContainsKey("items") ? index["items"] : null) == null) index["items"] = new Dictionary<string, object>();
            return new VaultRef { Dir = path, Index = index };
        }

        /// <summary>The item under any spelling of its name, or null.</summary>
        public static Dictionary<string, object> ReadItem(VaultRef vault, string name) { return ReadKey(vault, KeyIn(vault, name)); }

        /// <summary>The item of that key, or null.</summary>
        static Dictionary<string, object> ReadKey(VaultRef vault, string key)
        {
            object e;
            if (!vault.Items.TryGetValue(key, out e) || D(e) == null) return null;
            try
            {
                var rec = ReadJson(Path.Combine(vault.Dir, "items", S(D(e), "dir"), "item.json"));
                return rec != null && D(rec.ContainsKey("item") ? rec["item"] : null) != null ? rec : null;
            }
            catch { return null; }
        }

        /// <summary>Full path of the current file of that kind, or "" when the item has none.</summary>
        public static string FilePath(VaultRef vault, Dictionary<string, object> record, string kind)
        {
            var f = record == null ? null : D(FileOf(record, kind));
            if (f == null) return "";
            string path = Path.Combine(vault.Dir, "items", DirOf(S(record, "name")), RevDir(I(f, "rev")), S(f, "name"));
            return File.Exists(path) ? path : "";
        }
        static object FileOf(Dictionary<string, object> record, string kind)
        {
            object files, f;
            return record.TryGetValue("files", out files) && D(files) != null && D(files).TryGetValue(kind, out f) ? f : null;
        }
        static Dictionary<string, object> OwnerDict(Dictionary<string, object> record)
        {
            object o;
            return record != null && record.TryGetValue("owner", out o) ? D(o) : null;
        }
        /// <summary>The user name of the owner, or "".</summary>
        public static string OwnerOf(VaultRef vault, string name) { return S(OwnerDict(ReadItem(vault, name)), "user"); }

        // ---------------- the write lock ----------------
        /// <summary>One writer at a time: vault.lock exists for the length of a write. Inside, the index is read again,
        /// so a program that opened the vault a while ago does not write an old list back over a newer one.</summary>
        static T Locked<T>(VaultRef vault, string user, Func<T> work)
        {
            string file = Path.Combine(vault.Dir, "vault.lock");
            DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
            for (;;)
            {
                try
                {
                    using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                    {
                        var b = Encoding.UTF8.GetBytes(Ser().Serialize(new Dictionary<string, object> { { "user", user ?? "" }, { "machine", Environment.MachineName }, { "at", NowIso() } }));
                        f.Write(b, 0, b.Length);
                    }
                    break;
                }
                catch (IOException)
                {
                    DateTime since;
                    bool known = false;
                    try { known = DateTime.TryParse(S(ReadJson(file), "at"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out since); }
                    catch { since = DateTime.MinValue; }   // being written or removed right now
                    if (known && (DateTime.UtcNow - since).TotalSeconds > LockStaleSeconds) { try { File.Delete(file); } catch { } continue; }
                    if (DateTime.UtcNow > giveUp) throw new VaultException("the vault is busy (another program is writing to it); try again in a moment");
                    Thread.Sleep(100);
                }
            }
            try
            {
                var fresh = ReadJson(Path.Combine(vault.Dir, "vault.json"));
                if (D(fresh.ContainsKey("items") ? fresh["items"] : null) == null) fresh["items"] = new Dictionary<string, object>();
                vault.Index = fresh;
                return work();
            }
            finally { try { File.Delete(file); } catch { } }
        }

        static Dictionary<string, object> IndexEntry(Dictionary<string, object> record, string folder, string at)
        {
            var e = new Dictionary<string, object> { { "name", S(record, "name") } };
            if (S(record, "number") != "") e["number"] = S(record, "number");
            string kind = S(D(record["item"]), "kind");
            e["kind"] = kind == "" ? "other" : kind;
            e["rev"] = I(record, "rev");
            e["dir"] = folder;
            e["files"] = FileKinds.Where(k => FileOf(record, k) != null).Cast<object>().ToArray();
            e["children"] = A(record, "children").Count;
            if (OwnerDict(record) != null) e["owner"] = S(OwnerDict(record), "user");
            if (S(record, "project") != "") e["project"] = S(record, "project");
            e["updatedAt"] = at;
            return e;
        }
        static void WriteIndex(VaultRef vault, string at)
        {
            vault.Index["updatedAt"] = at;
            WriteJson(Path.Combine(vault.Dir, "vault.json"), vault.Index);
        }

        // ---------------- check-in ----------------
        /// <summary>Puts parts and assemblies into the vault. An item owned by someone other than <paramref name="by"/>
        /// is left as it is and listed in Locked.</summary>
        public static VaultReport Checkin(VaultRef vault, IEnumerable<VaultEntry> entries, string by, string at = null, string note = "")
        {
            return Locked(vault, by, () => CheckinLocked(vault, entries, by ?? "", at ?? NowIso(), note ?? ""));
        }

        static VaultReport CheckinLocked(VaultRef vault, IEnumerable<VaultEntry> entries, string by, string at, string note)
        {
            var report = new VaultReport();
            bool touched = false;
            foreach (var e in entries)
            {
                // a plain file is in the vault under its whole name; a part or an assembly under the name without the CAD spelling
                bool plain = S(e.Item, "kind") == PlainKind;
                string key = plain ? PlainKey(e.Name) : KeyOf(e.Name);
                if (key == "") continue;
                string folder = DirOf(e.Name);
                string itemDir = Path.Combine(vault.Dir, "items", folder);
                var old = ReadKey(vault, key);
                // the folder of another document (a plain file of that very name) is never written into
                if (old == null && vault.Items.Any(kv => kv.Key != key && string.Equals(S(D(kv.Value), "dir"), folder, StringComparison.OrdinalIgnoreCase)))
                { report.Missing.Add(e.Name + " (a document of that name is in the vault)"); continue; }
                if (old != null && OwnerDict(old) != null && S(OwnerDict(old), "user") != by) { report.Locked.Add(e.Name); continue; }
                // an item already in the vault stays in its project; a new one goes where the entry says
                string project = old != null ? S(old, "project") : ExistingProject(vault, e.Project);
                if (!AccessOf(vault, by, project).CanWrite) { report.Denied.Add(e.Name); continue; }
                var children = e.Children.Where(c => KeyOf(c.Key) != "" && c.Value > 0)
                    .Select(c => (object)new Dictionary<string, object> { { "key", KeyOf(c.Key) }, { "name", c.Key }, { "qty", Whole(c.Value) } }).ToArray();
                var item = new Dictionary<string, object>(e.Item ?? new Dictionary<string, object>());
                if (!item.ContainsKey("name")) item["name"] = e.Name;
                foreach (var k in new[] { "id", "children", "files" }) item.Remove(k);
                var changed = new List<string>();
                // compared against the stored data itself, not the stored hash: another tool may write numbers differently
                if (old == null || DataSha1(old["item"], A(old, "children")) != DataSha1(item, children)) changed.Add("item");
                var incoming = new List<string[]>();   // kind, source, sha1, file name
                foreach (var kind in FileKinds)
                {
                    string src;
                    if (e.Files == null || !e.Files.TryGetValue(kind, out src) || string.IsNullOrEmpty(src)) continue;
                    if (!File.Exists(src)) { report.Missing.Add(e.Name + " (" + kind + ")"); continue; }
                    string digest = Sha1File(src);
                    if (old != null && S(D(FileOf(old, kind)), "sha1") == digest) continue;
                    string ext = "." + kind;
                    if (KeepsExt.Contains(kind)) { var m = Regex.Match(src, @"\.[A-Za-z0-9_]+$"); if (m.Success) ext = m.Value; }
                    // a plain file keeps the name it has; a file of a part is named after the part
                    string stored = kind == PlainKind ? folder : folder + ext;
                    // one file of a name in the working folder: the name of a plain file of the vault is not taken twice
                    if (!plain && IsPlainName(vault, stored)) { report.Missing.Add(e.Name + " (" + kind + ": a file named " + stored + " is in the vault)"); continue; }
                    incoming.Add(new[] { kind, src, digest, stored });
                    changed.Add(kind);
                }
                if (changed.Count == 0) { report.Unchanged.Add(e.Name); continue; }
                int rev = (old == null ? 0 : I(old, "rev")) + 1;
                var files = old != null && D(old.ContainsKey("files") ? old["files"] : null) != null ? new Dictionary<string, object>(D(old["files"])) : new Dictionary<string, object>();
                Directory.CreateDirectory(incoming.Count > 0 ? Path.Combine(itemDir, RevDir(rev)) : itemDir);
                foreach (var f in incoming)
                {
                    string dest = Path.Combine(itemDir, RevDir(rev), f[3]);
                    CopyOver(f[1], dest);
                    SetWritable(dest, false);
                    files[f[0]] = new Dictionary<string, object> { { "name", f[3] }, { "rev", rev }, { "sha1", f[2] }, { "bytes", new FileInfo(dest).Length } };
                }
                // what this version does not know about an item (written by a newer tool) is kept as it is
                var record = old != null ? new Dictionary<string, object>(old) : new Dictionary<string, object>();
                record["format"] = ItemFormat; record["version"] = Version; record["key"] = key; record["name"] = e.Name;
                if (S(item, "number") != "") record["number"] = S(item, "number"); else record.Remove("number");
                if (project != "") record["project"] = project; else record.Remove("project");
                record["rev"] = rev;
                record["dataSha1"] = DataSha1(item, children);
                record["item"] = item;
                record["children"] = children;
                record["files"] = files;
                object source = e.Source ?? (old != null && old.ContainsKey("source") ? old["source"] : null);
                if (source != null) record["source"] = source;
                var history = old == null ? new List<object>() : A(old, "history");
                var entry = new Dictionary<string, object> { { "rev", rev }, { "at", at }, { "by", by }, { "note", note }, { "changed", changed.Cast<object>().ToArray() } };
                if (e.Major && old != null) entry["major"] = true;
                if (!string.IsNullOrEmpty(e.CadVersion)) entry["cadVersion"] = e.CadVersion;   // which release the CAD file of this revision is saved in
                history.Add(entry);
                record["history"] = history.ToArray();
                WriteJson(Path.Combine(itemDir, "item.json"), record);
                vault.Items[key] = IndexEntry(record, folder, at);
                if (old != null) report.Updated.Add(new KeyValuePair<string, int>(e.Name, rev)); else report.Added.Add(e.Name);
                report.Changed[e.Name] = changed;
                touched = true;
            }
            if (touched) WriteIndex(vault, at);
            return report;
        }
        /// <summary>A whole quantity is written as a whole number (2, not 2.0), as the other tools write it.</summary>
        static object Whole(double q) { return Math.Abs(q - Math.Round(q)) < 1e-9 ? (object)(int)Math.Round(q) : q; }

        /// <summary>Keys of the items nothing else contains: the finished products.</summary>
        public static List<string> RootsOf(VaultRef vault)
        {
            var used = new HashSet<string>();
            var asm = new List<string>();
            foreach (var kv in vault.Items)
            {
                if (I(D(kv.Value), "children") <= 0) continue;
                asm.Add(kv.Key);
                foreach (var c in A(ReadItem(vault, S(D(kv.Value), "name")), "children")) used.Add(S(D(c), "key"));
            }
            return asm.Where(k => !used.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        }

        // ---------------- ownership ----------------
        static Dictionary<string, object> MustHave(VaultRef vault, string name)
        {
            var record = ReadItem(vault, name);
            if (record == null) throw new VaultException("\"" + name + "\" is not in the vault");
            return record;
        }
        static VaultException OwnedBy(Dictionary<string, object> record)
        {
            return new VaultException("\"" + S(record, "name") + "\" is owned by " + S(OwnerDict(record), "user") + " since " + S(OwnerDict(record), "at"));
        }
        static void WriteOwner(VaultRef vault, Dictionary<string, object> record, Dictionary<string, object> owner, string at)
        {
            var next = new Dictionary<string, object>(record);
            if (owner != null) next["owner"] = owner; else next.Remove("owner");
            WriteRecord(vault, next, at);
        }
        /// <summary>The item's own record first, then its line in the index (item.json is the truth, the index a list of it).</summary>
        static void WriteRecord(VaultRef vault, Dictionary<string, object> next, string at)
        {
            var record = next;
            string key = S(record, "key");
            object entry;
            vault.Items.TryGetValue(key, out entry);
            string folder = S(D(entry), "dir");
            if (folder == "") folder = DirOf(S(record, "name"));
            WriteJson(Path.Combine(vault.Dir, "items", folder, "item.json"), next);
            string updated = S(D(entry), "updatedAt");
            vault.Items[key] = IndexEntry(next, folder, updated == "" ? at : updated);
            WriteIndex(vault, at);
        }
        static void SetCopiesWritable(string workDir, string key, bool yes)
        {
            if (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) return;
            foreach (var kv in D(ReadWork(workDir)["files"]))
                if (S(D(kv.Value), "key") == key) SetWritable(Path.Combine(workDir, kv.Key), yes);
        }

        /// <summary>The item becomes yours to change. With a working folder, your copies of its files become writable.</summary>
        public static void TakeOwnership(VaultRef vault, string name, string user, string workDir = null, string at = null)
        {
            at = at ?? NowIso();
            string key = Locked(vault, user, () =>
            {
                var record = MustHave(vault, name);
                if (OwnerDict(record) != null && S(OwnerDict(record), "user") != user) throw OwnedBy(record);
                RequireWrite(vault, user, record, "take ownership of");
                if (OwnerDict(record) == null) WriteOwner(vault, record, new Dictionary<string, object> { { "user", user ?? "" }, { "machine", Environment.MachineName }, { "at", at } }, at);
                return S(record, "key");
            });
            SetCopiesWritable(workDir, key, true);
        }

        /// <summary>Gives the ownership back without a check-in. <paramref name="force"/> takes it from another owner.</summary>
        public static void ReleaseOwnership(VaultRef vault, string name, string user, bool force = false, string workDir = null, string at = null)
        {
            at = at ?? NowIso();
            string key = Locked(vault, user, () =>
            {
                var record = MustHave(vault, name);
                if (OwnerDict(record) != null && S(OwnerDict(record), "user") != user && !force) throw OwnedBy(record);
                if (OwnerDict(record) != null && S(OwnerDict(record), "user") != user) RequireAdmin(vault, user);   // taking it from someone else
                if (OwnerDict(record) != null) WriteOwner(vault, record, null, at);
                return S(record, "key");
            });
            SetCopiesWritable(workDir, key, false);
        }

        // ---------------- the working folder ----------------
        static Dictionary<string, object> ReadWork(string workDir)
        {
            string file = Path.Combine(workDir, WorkFile);
            if (File.Exists(file))
            {
                try
                {
                    var w = ReadJson(file);
                    if (w != null && S(w, "format") == WorkFormat && D(w.ContainsKey("files") ? w["files"] : null) != null) return w;
                }
                catch { /* unreadable: start again */ }
            }
            return new Dictionary<string, object> { { "format", WorkFormat }, { "version", 1 }, { "files", new Dictionary<string, object>() } };
        }
        static void WriteWork(string workDir, Dictionary<string, object> work) { WriteJson(Path.Combine(workDir, WorkFile), work); }

        // ---------------- the digests of the working copies, remembered ----------------
        // Whether a working copy differs from the vault's file is known from its digest. Reading every copy for that
        // each time the list is opened takes long on a slow disk and grows with the vault, so a digest is remembered
        // together with the size and the time of writing the copy had (<working folder>\.vault-hashes.json), and the
        // copy is read again only when one of the two changed. This file is this program's own: the other tools
        // neither need it nor touch it, and deleting it only makes the next opening read the copies once more.
        const string HashFile = ".vault-hashes.json";
        sealed class WorkHashes
        {
            public string Dir = "";
            public Dictionary<string, object> Files = new Dictionary<string, object>();
            public bool Changed;
        }
        static WorkHashes ReadHashes(string workDir)
        {
            var h = new WorkHashes { Dir = workDir };
            try
            {
                string file = Path.Combine(workDir, HashFile);
                var d = File.Exists(file) ? ReadJson(file) : null;
                var files = d == null ? null : D(d.ContainsKey("files") ? d["files"] : null);
                if (files != null) h.Files = files;
            }
            catch { /* unreadable: every copy is read once more */ }
            return h;
        }
        /// <summary>The digest of a working copy; remembered while its size and time of writing stay what they were.</summary>
        static string Sha1Work(WorkHashes h, string path)
        {
            if (h == null) return Sha1File(path);
            var info = new FileInfo(path);   // taken before the reading: a change during it is seen next time
            string key = info.Name.ToLowerInvariant();
            string bytes = info.Length.ToString(CultureInfo.InvariantCulture), time = info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            object v;
            var known = h.Files.TryGetValue(key, out v) ? D(v) : null;
            if (known != null && S(known, "bytes") == bytes && S(known, "time") == time && S(known, "sha1") != "") return S(known, "sha1");
            string digest = Sha1File(path);
            h.Files[key] = new Dictionary<string, object> { { "bytes", bytes }, { "time", time }, { "sha1", digest } };
            h.Changed = true;
            return digest;
        }
        static void WriteHashes(WorkHashes h)
        {
            if (h == null || !h.Changed) return;
            h.Changed = false;
            try { WriteJson(Path.Combine(h.Dir, HashFile), new Dictionary<string, object> { { "format", "routefab-work-hashes" }, { "files", h.Files } }); }
            catch { /* the folder cannot be written to: the copies are read again next time */ }
        }

        /// <summary>The revision the working copy of that file was made from, as the working folder remembers it;
        /// 0 = the vault did not put that file there.</summary>
        public static int WorkRevision(string workDir, string fileName)
        {
            if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(workDir)) return 0;
            var known = Known(ReadWork(workDir), fileName);
            return known == null ? 0 : I(known, "rev");
        }

        /// <summary>The release year of the CAD file a document has at a revision ("2016"). A revision that did not
        /// change the CAD file (only a flat pattern, a drawing PDF, the export of another program...) carries the year
        /// on; a revision that changed the CAD file without telling the release is not known ("") - nothing is
        /// guessed. Only a year counts: the version another CAD program wrote with its own revision says nothing about
        /// this file.</summary>
        public static string CadYearAt(Dictionary<string, object> record, int rev)
        {
            if (record == null) return "";
            string year = "";
            foreach (var e in A(record, "history").Select(D).Where(e => e != null && I(e, "rev") <= rev).OrderBy(e => I(e, "rev")))
            {
                string told = S(e, "cadVersion").Trim();
                if (Regex.IsMatch(told, @"^(?:19|20)\d\d$")) year = told;
                else if (A(e, "changed").Any(c => Convert.ToString(c) == "cad")) year = "";
            }
            return year;
        }
        static Dictionary<string, object> Known(Dictionary<string, object> work, string fileName)
        {
            object v;
            return D(work["files"]).TryGetValue(fileName.ToLowerInvariant(), out v) ? D(v) : null;
        }
        static void Remember(Dictionary<string, object> work, Dictionary<string, object> record, string kind, Dictionary<string, object> f, string at)
        {
            D(work["files"])[S(f, "name").ToLowerInvariant()] = new Dictionary<string, object> { { "item", S(record, "name") }, { "key", S(record, "key") }, { "kind", kind }, { "rev", I(f, "rev") }, { "sha1", S(f, "sha1") }, { "at", at } };
        }
        static string Stamp(string iso) { string s = Regex.Replace(iso ?? "", "[-:]", "").Replace("T", "-"); return s.Length > 15 ? s.Substring(0, 15) : s; }

        static bool Named(IEnumerable<string> files, string fileName) { return files != null && files.Contains(fileName, StringComparer.OrdinalIgnoreCase); }

        /// <summary>What "open" has to ask about first: files of the working folder that are not the vault's (changed
        /// here, or never put here by the vault) and are not older than the vault's file - the vault is the older
        /// one. A copy the vault itself put there is never listed, whatever revision it is of; neither is a changed
        /// file that is older than the vault's (the vault's file simply replaces it).</summary>
        public static List<VaultNewer> NewerInWork(VaultRef vault, string name, string workDir, string user, IEnumerable<string> kinds = null)
        {
            var result = new List<VaultNewer>();
            var record = ReadItem(vault, name);
            if (record == null || string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) return result;
            var work = ReadWork(workDir);
            bool mine = OwnerDict(record) != null && S(OwnerDict(record), "user") == user;
            foreach (var kind in kinds ?? FileKinds)
            {
                var f = D(FileOf(record, kind));
                string src = FilePath(vault, record, kind);
                if (f == null || src == "") continue;
                string dest = Path.Combine(workDir, S(f, "name"));
                if (!File.Exists(dest)) continue;
                string digest;
                try { digest = Sha1File(dest); }
                catch (IOException) { continue; }   // held by another program right now: nothing can be said of it
                var known = Known(work, S(f, "name"));
                if (digest == S(f, "sha1") || (known != null && digest == S(known, "sha1"))) continue;
                DateTime here = File.GetLastWriteTimeUtc(dest), there = File.GetLastWriteTimeUtc(src);
                if (here < there) continue;
                result.Add(new VaultNewer { Name = S(record, "name"), Kind = kind, File = S(f, "name"), Path = dest, Label = LabelAt(record, I(f, "rev")), WorkAt = here, VaultAt = there, Mine = mine, Known = known != null });
            }
            return result;
        }

        /// <summary>Copies the current files of an item into the working folder (the "open" of a PDM). A current copy
        /// is left alone. A copy changed by the owner is unfinished work and is kept. A copy changed by someone who does
        /// not own the item is kept when it is not older than the vault's file (a newer file is never overwritten
        /// without a word) and is overwritten by the vault's file when it is older. No copy is made of what is
        /// overwritten: the working folder holds one file of a name, the original.</summary>
        /// <param name="keep">file names of changed copies that stay as they are, whatever the rule says (the person was asked)</param>
        /// <param name="replace">file names of changed copies the vault's file overwrites, the owner's too (the person was asked)</param>
        public static List<VaultCopy> Checkout(VaultRef vault, string name, string workDir, string user, IEnumerable<string> kinds = null, string at = null,
            IEnumerable<string> keep = null, IEnumerable<string> replace = null)
        {
            var record = MustHave(vault, name);
            if (!AccessOf(vault, user, S(record, "project")).CanRead) throw new VaultException(user + " may not open \"" + S(record, "name") + "\": " + AccessOf(vault, user, S(record, "project")).Why);
            at = at ?? NowIso();
            bool mine = OwnerDict(record) != null && S(OwnerDict(record), "user") == user;
            Directory.CreateDirectory(workDir);
            var work = ReadWork(workDir);
            var result = new List<VaultCopy>();
            foreach (var kind in kinds ?? FileKinds)
            {
                var f = D(FileOf(record, kind));
                string src = FilePath(vault, record, kind);
                if (f == null || src == "") continue;
                string fileName = S(f, "name");
                string dest = Path.Combine(workDir, fileName);
                var known = Known(work, fileName);
                string state = "copied";
                if (File.Exists(dest))
                {
                    string digest = Sha1File(dest);
                    if (digest == S(f, "sha1")) state = "current";
                    else if (known != null && digest == S(known, "sha1")) state = "copied";   // untouched, the vault has moved on
                    else if (Named(keep, fileName)) state = "kept";
                    else if (Named(replace, fileName)) state = "replaced";
                    else state = mine || File.GetLastWriteTimeUtc(dest) >= File.GetLastWriteTimeUtc(src) ? "kept" : "replaced";
                }
                if (state == "copied" || state == "replaced") CopyOver(src, dest);
                if (state != "kept" || known == null) Remember(work, record, kind, f, at);
                SetWritable(dest, mine);
                result.Add(new VaultCopy { Kind = kind, Path = dest, State = state, Writable = mine });
            }
            WriteWork(workDir, work);
            return result;
        }

        /// <summary>Per file kind: none (no copy) | current | modified (changed here) | outdated (the vault has a newer one)
        /// | busy (held by another program, unreadable now). A DXF / PDF / STEP that differs from the vault's and was
        /// saved before it is outdated too: the vault has the newer one.</summary>
        public static Dictionary<string, string> WorkState(VaultRef vault, string name, string workDir)
        {
            bool there = !string.IsNullOrEmpty(workDir) && Directory.Exists(workDir);
            var hashes = there ? ReadHashes(workDir) : null;
            var result = WorkState(vault, ReadItem(vault, name), workDir, there ? ReadWork(workDir) : null, hashes);
            WriteHashes(hashes);
            return result;
        }
        /// <summary>The same for a record already read, with the working folder's own files read once for many records.</summary>
        static Dictionary<string, string> WorkState(VaultRef vault, Dictionary<string, object> record, string workDir, Dictionary<string, object> work, WorkHashes hashes)
        {
            var result = new Dictionary<string, string>();
            foreach (var kind in FileKinds)
            {
                var f = record == null ? null : D(FileOf(record, kind));
                string dest = f == null || string.IsNullOrEmpty(workDir) ? "" : Path.Combine(workDir, S(f, "name"));
                if (f == null || work == null || !File.Exists(dest)) { result[kind] = "none"; continue; }
                string digest;
                try { digest = Sha1Work(hashes, dest); }
                catch (IOException) { result[kind] = "busy"; continue; }   // said as it is; the rest of the list still shows
                var known = Known(work, S(f, "name"));
                result[kind] = digest == S(f, "sha1") ? "current" : known != null && digest == S(known, "sha1") ? "outdated"
                    : ExportKinds.Contains(kind) && OlderThan(dest, FilePath(vault, record, kind)) ? "outdated" : "modified";
            }
            return result;
        }
        static string Worst(Dictionary<string, string> states)
        {
            foreach (var s in new[] { "busy", "modified", "outdated", "current" }) if (states.ContainsValue(s)) return s;
            return "none";
        }

        /// <summary>Puts the owner's changed working copies into the vault as the next revision. The document itself
        /// (cad, f3d, drw) goes in when it is changed. A DXF / PDF / STEP of the working folder that differs from the
        /// vault's is not taken when it is older than the vault's file, and a newer one is taken only when the person
        /// said so: the vault never put such files there, they may be anything of that name.</summary>
        /// <param name="files">kind -> path, for files that are not copies from the vault (a fresh export)</param>
        /// <param name="children">new structure from the CAD system; null = the structure stays</param>
        /// <param name="take">file names of DXF / PDF / STEP of the working folder that go in (the person was asked)</param>
        /// <param name="left">filled with the DXF / PDF / STEP of the working folder that differ from the vault's and were not taken</param>
        /// <param name="cadVersion">the release the CAD file is saved in ("2016"); null or "" = not told</param>
        /// <returns>the revision, and what changed (empty = nothing changed, no new revision)</returns>
        public static KeyValuePair<int, List<string>> CheckinWork(VaultRef vault, string name, string workDir, string user, string note = "", bool keep = false,
            string at = null, Dictionary<string, string> files = null, List<KeyValuePair<string, double>> children = null, bool major = false,
            IEnumerable<string> take = null, List<VaultLeft> left = null, string cadVersion = null)
        {
            var notTaken = new List<string>();
            var record = MustHave(vault, name);
            if (OwnerDict(record) == null) throw new VaultException("take ownership of \"" + S(record, "name") + "\" before checking it in");
            if (S(OwnerDict(record), "user") != user) throw OwnedBy(record);
            Directory.CreateDirectory(workDir);
            var work = ReadWork(workDir);
            var paths = files == null ? new Dictionary<string, string>() : new Dictionary<string, string>(files);
            foreach (var kind in FileKinds)
            {
                var f = D(FileOf(record, kind));
                if (f == null || paths.ContainsKey(kind)) continue;
                string dest = Path.Combine(workDir, S(f, "name"));
                if (!File.Exists(dest)) continue;
                string digest = Sha1File(dest);
                if (digest == S(f, "sha1")) continue;
                var known = Known(work, S(f, "name"));
                if (ExportKinds.Contains(kind))
                {
                    if (known != null && digest == S(known, "sha1")) continue;   // an untouched copy the vault put there; the vault has moved on
                    if (!Named(take, S(f, "name")))
                    {
                        if (left != null) left.Add(new VaultLeft { Kind = kind, File = S(f, "name"), Why = OlderThan(dest, FilePath(vault, record, kind)) ? "older" : "newer" });
                        notTaken.Add(kind);
                        continue;
                    }
                }
                else if (known != null && I(known, "rev") < I(f, "rev") && !B(known, "older"))   // an older revision chosen on purpose goes in: that is going back
                    throw new VaultException("the working copy of \"" + S(record, "name") + "\" was made from an older revision (r" + I(known, "rev") + ") than the vault now holds (r" + I(f, "rev") + "); open it again first");
                paths[kind] = dest;
            }
            // Going back: with the CAD file of an older revision its flat pattern, drawing PDF and STEP of that revision
            // come back too, unless newer ones are given - the vault's newest ones belong to the file that is left behind.
            var cadFile = D(FileOf(record, "cad"));
            var cadKnown = cadFile == null ? null : Known(work, S(cadFile, "name"));
            string cadGiven;
            if (cadKnown != null && B(cadKnown, "older") && paths.TryGetValue("cad", out cadGiven)
                && string.Equals(Path.GetFullPath(cadGiven), Path.GetFullPath(Path.Combine(workDir, S(cadFile, "name"))), StringComparison.OrdinalIgnoreCase))
                foreach (var kind in ExportKinds)
                {
                    var f = D(FileOf(record, kind));
                    if (f == null || paths.ContainsKey(kind)) continue;
                    string was = FileAtRevision(vault, record, kind, I(cadKnown, "rev"));
                    if (was == "" || Sha1File(was) == S(f, "sha1")) continue;
                    paths[kind] = was;
                    // the working folder's untouched copy of what was the newest one follows
                    string copy = Path.Combine(workDir, S(f, "name"));
                    if (File.Exists(copy) && Sha1File(copy) == S(f, "sha1"))
                    {
                        bool readOnly = (File.GetAttributes(copy) & FileAttributes.ReadOnly) != 0;
                        CopyOver(was, copy);
                        SetWritable(copy, !readOnly);
                    }
                }
            at = at ?? NowIso();
            var entry = new VaultEntry { Name = S(record, "name"), Item = D(record["item"]), Files = paths, Major = major };
            entry.Children = children ?? A(record, "children").Select(c => new KeyValuePair<string, double>(S(D(c), "name"), N(D(c), "qty"))).ToList();
            if (!string.IsNullOrEmpty(cadVersion))
            {
                // the release goes in with the revision and with the document; what else the document knows of its source stays
                entry.CadVersion = cadVersion;
                var had = record.ContainsKey("source") ? D(record["source"]) : null;
                entry.Source = had != null ? new Dictionary<string, object>(had) : new Dictionary<string, object>();
                entry.Source["cadVersion"] = cadVersion;
            }
            var report = Checkin(vault, new[] { entry }, user, at, note);
            var now = ReadItem(vault, entry.Name);
            foreach (var kind in FileKinds)
            {
                var f = D(FileOf(now, kind));
                if (f != null && File.Exists(Path.Combine(workDir, S(f, "name"))) && !notTaken.Contains(kind)) Remember(work, now, kind, f, at);
            }
            WriteWork(workDir, work);
            if (!keep) ReleaseOwnership(vault, entry.Name, user, false, workDir, at);
            return report.Updated.Count > 0
                ? new KeyValuePair<int, List<string>>(report.Updated[0].Value, report.Changed[entry.Name])
                : new KeyValuePair<int, List<string>>(I(now, "rev"), new List<string>());
        }

        /// <summary>Everything the vault window shows, in one call.</summary>
        public static VaultList List(VaultRef vault, string workDir, string user)
        {
            var fresh = Open(vault.Dir);
            vault.Index = fresh.Index;   // the caller's own view moves on with the list
            var list = new VaultList { Name = S(fresh.Index, "name"), Roots = RootsOf(fresh), Admin = AccessOf(fresh, user, "").Admin };
            list.Projects = Projects(fresh).Where(p => SeesProject(fresh, user, p)).ToList();
            // the working folder's own files are read once for the whole list, and each record once
            bool there = !string.IsNullOrEmpty(workDir) && Directory.Exists(workDir);
            var work = there ? ReadWork(workDir) : null;
            var hashes = there ? ReadHashes(workDir) : null;
            foreach (var kv in fresh.Items)
            {
                var record = ReadItem(fresh, S(D(kv.Value), "name"));
                if (record == null) continue;
                var access = AccessOf(fresh, user, S(record, "project"));
                if (!access.CanRead) continue;   // not shown at all, as if it were not there
                var owner = OwnerDict(record);
                string kind = S(D(record["item"]), "kind");
                var row = new VaultRow
                {
                    Key = kv.Key, Name = S(record, "name"), Number = S(record, "number"), Kind = kind == "" ? "other" : kind, Rev = I(record, "rev"),
                    Owner = S(owner, "user"), OwnerSince = S(owner, "at"), Mine = owner != null && S(owner, "user") == user,
                    Work = Worst(WorkState(fresh, record, workDir, work, hashes)), UpdatedAt = S(D(kv.Value), "updatedAt"),
                    Files = FileKinds.Where(k => FileOf(record, k) != null).ToList(),
                    Project = S(record, "project"), Access = access.CanWrite ? "write" : access.Level, Label = LabelAt(record, I(record, "rev")),
                    Description = DescriptionOf(record),
                    CadFile = S(D(FileOf(record, "cad")), "name"), DrwFile = S(D(FileOf(record, "drw")), "name"),
                };
                if (row.DrwFile != "") row.DrwLabel = LabelAt(record, Math.Max(1, I(D(FileOf(record, "drw")), "rev")));
                if (row.CadFile != "") { row.CadYear = CadYearAt(record, row.Rev); row.CadPath = FilePath(vault, record, "cad") ?? ""; }
                foreach (var c in A(record, "children"))
                {
                    row.Children.Add(new KeyValuePair<string, double>(S(D(c), "key"), N(D(c), "qty")));
                    row.ChildNames[S(D(c), "key")] = S(D(c), "name");
                }
                foreach (var h in A(record, "history").AsEnumerable().Reverse())
                {
                    string when = S(D(h), "at").Replace("T", " ");
                    string label = LabelAt(record, I(D(h), "rev"));
                    row.Revisions.Add(new KeyValuePair<int, string>(I(D(h), "rev"), label));
                    row.History.Add(label + "  " + (when.Length > 16 ? when.Substring(0, 16) : when) + "  " + S(D(h), "by") + (S(D(h), "note") == "" ? "" : "  -  " + S(D(h), "note")));
                }
                foreach (var n in A(record, "notes").AsEnumerable().Reverse())
                {
                    string when = S(D(n), "at").Replace("T", " ");
                    row.Notes.Add((when.Length > 16 ? when.Substring(0, 16) : when) + "  " + S(D(n), "by") + ":  " + S(D(n), "text"));
                }
                list.Items.Add(row);
            }
            WriteHashes(hashes);
            return list;
        }
    }
}
