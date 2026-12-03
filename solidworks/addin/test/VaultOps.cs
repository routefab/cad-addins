// Runs vault operations through the SolidWorks add-in's C# code (src/Vault.cs), for LaserCAM pdm/test/conformance.test.mjs.
//
//   vault-ops.exe <vault folder> <working folder> <file with the operations as JSON>
//
// Each operation is {"op": ..., "user": ..., ...}; the results are printed as one JSON list, in the same shape the
// Node and Python drivers give, so the three implementations can be compared.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using LaserCAM.SolidWorks;

static class VaultOps
{
    static Dictionary<string, object> D(object o) { return o as Dictionary<string, object>; }
    static string S(Dictionary<string, object> d, string k) { return Vault.S(d, k); }
    static bool B(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string vaultDir = args[0], work = args[1];
        var ops = (object[])ser.DeserializeObject(File.ReadAllText(args[2], Encoding.UTF8));
        var vault = Vault.Open(vaultDir, true);
        var results = new List<object>();
        foreach (var raw in ops)
        {
            var o = D(raw);
            string user = S(o, "user") == "" ? "cs" : S(o, "user");
            string name = S(o, "name");
            try
            {
                switch (S(o, "op"))
                {
                    case "take": Vault.TakeOwnership(vault, name, user, work); results.Add("ok"); break;
                    case "release": Vault.ReleaseOwnership(vault, name, user, B(o, "force"), work); results.Add("ok"); break;
                    case "checkout":
                    {
                        var kinds = Vault.A(o, "kinds").Select(k => (string)k).ToList();
                        Func<string, List<string>> named = k => o.ContainsKey(k) ? Vault.A(o, k).Select(f => (string)f).ToList() : null;
                        var got = Vault.Checkout(vault, name, work, user, kinds.Count > 0 ? kinds : null, null, named("keep"), named("replace"));
                        results.Add(new Dictionary<string, object> { { "files", got.Select(f => (object)new Dictionary<string, object> { { "kind", f.Kind }, { "path", f.Path }, { "state", f.State }, { "writable", f.Writable } }).ToArray() } });
                        break;
                    }
                    case "newer":
                    {
                        vault = Vault.Open(vaultDir);
                        var kinds = Vault.A(o, "kinds").Select(k => (string)k).ToList();
                        results.Add(Vault.NewerInWork(vault, name, work, user, kinds.Count > 0 ? kinds : null).Select(n => (object)new Dictionary<string, object>
                        {
                            { "name", n.Name }, { "kind", n.Kind }, { "file", n.File }, { "mine", n.Mine }, { "known", n.Known }, { "label", n.Label },
                            { "workAt", n.WorkAt.ToString("o") }, { "vaultAt", n.VaultAt.ToString("o") },
                        }).ToArray());
                        break;
                    }
                    case "write":
                    {
                        string path = Path.Combine(work, S(o, "file"));
                        if (S(o, "mtime") != "" && File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);   // a person takes the read-only mark off by hand
                        File.WriteAllText(path, S(o, "text"), new UTF8Encoding(false));
                        if (S(o, "mtime") != "") File.SetLastWriteTimeUtc(path, DateTime.Parse(S(o, "mtime"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));
                        results.Add("ok");
                        break;
                    }
                    case "checkin_work":
                    {
                        List<KeyValuePair<string, double>> children = null;
                        if (o.ContainsKey("children") && o["children"] != null) children = Vault.A(o, "children").Select(c => new KeyValuePair<string, double>(S(D(c), "name"), Vault.N(D(c), "qty"))).ToList();
                        Dictionary<string, string> files = null;
                        if (o.ContainsKey("files") && D(o["files"]) != null) files = D(o["files"]).ToDictionary(f => f.Key, f => Convert.ToString(f.Value));
                        var take = o.ContainsKey("take") && o["take"] != null ? Vault.A(o, "take").Select(f => (string)f).ToList() : null;
                        var left = new List<VaultLeft>();
                        var done = Vault.CheckinWork(vault, name, work, user, S(o, "note"), B(o, "keep"), null, files, children, B(o, "major"), take, left);
                        var answer = done.Value.Count > 0
                            ? new Dictionary<string, object> { { "rev", done.Key }, { "changed", done.Value.Cast<object>().ToArray() } }
                            : new Dictionary<string, object> { { "rev", done.Key }, { "unchanged", true } };
                        if (left.Count > 0) answer["left"] = left.Select(l => (object)new Dictionary<string, object> { { "kind", l.Kind }, { "file", l.File }, { "why", l.Why } }).ToArray();
                        results.Add(answer);
                        break;
                    }
                    case "checkin":
                    {
                        var entries = Vault.A(o, "entries").Select(e =>
                        {
                            var d = D(e);
                            var entry = new VaultEntry { Name = S(d, "name"), Item = D(d["item"]), Project = d.ContainsKey("project") ? S(d, "project") : null, Major = B(d, "major") };
                            foreach (var c in Vault.A(d, "children")) entry.Children.Add(new KeyValuePair<string, double>(S(D(c), "name"), Vault.N(D(c), "qty")));
                            if (d.ContainsKey("files") && D(d["files"]) != null) foreach (var f in D(d["files"])) entry.Files[f.Key] = Convert.ToString(f.Value);
                            return entry;
                        }).ToList();
                        var r = Vault.Checkin(vault, entries, user, null, S(o, "note"));
                        results.Add(new Dictionary<string, object>
                        {
                            { "added", r.Added.Cast<object>().ToArray() },
                            { "updated", r.Updated.Select(u => (object)new Dictionary<string, object> { { "name", u.Key }, { "rev", u.Value }, { "changed", r.Changed[u.Key].Cast<object>().ToArray() } }).ToArray() },
                            { "unchanged", r.Unchanged.Cast<object>().ToArray() },
                            { "locked", r.Locked.Select(n => (object)new Dictionary<string, object> { { "name", n }, { "owner", Vault.OwnerOf(vault, n) } }).ToArray() },
                            { "denied", r.Denied.Cast<object>().ToArray() },
                        });
                        break;
                    }
                    case "list":
                    {
                        var l = Vault.List(vault, work, user);
                        results.Add(new Dictionary<string, object>
                        {
                            { "name", l.Name }, { "roots", l.Roots.Cast<object>().ToArray() }, { "projects", l.Projects.Cast<object>().ToArray() }, { "admin", l.Admin },
                            { "items", l.Items.Select(i => (object)new Dictionary<string, object>
                                {
                                    { "key", i.Key }, { "name", i.Name }, { "number", i.Number }, { "kind", i.Kind }, { "rev", i.Rev }, { "files", i.Files.Cast<object>().ToArray() },
                                    { "children", i.Children.Select(c => (object)new Dictionary<string, object> { { "key", c.Key }, { "name", i.ChildNames[c.Key] }, { "qty", c.Value } }).ToArray() },
                                    { "owner", i.Owner }, { "mine", i.Mine }, { "work", i.Work }, { "project", i.Project }, { "label", i.Label }, { "access", i.Access }, { "drwFile", i.DrwFile }, { "drwLabel", i.DrwLabel },
                                    { "revisions", i.Revisions.Select(r => (object)r.Value).ToArray() }, { "notes", i.Notes.Cast<object>().ToArray() },
                                }).ToArray() },
                        });
                        break;
                    }
                    case "state": results.Add(Vault.WorkState(vault, name, work).ToDictionary(k => k.Key, k => (object)k.Value)); break;
                    // ---- administration (src/VaultAdmin.cs) ----
                    case "project_add": results.Add(Vault.AddProject(vault, user, S(o, "path"), S(o, "description"))); break;
                    case "project_rename": Vault.RenameProject(vault, user, S(o, "from"), S(o, "to")); results.Add("ok"); break;
                    case "project_delete": Vault.DeleteProject(vault, user, S(o, "path")); results.Add("ok"); break;
                    case "projects": vault = Vault.Open(vaultDir); results.Add(Vault.Projects(vault).Cast<object>().ToArray()); break;
                    case "change_project": Vault.ChangeProject(vault, user, name, S(o, "project")); results.Add("ok"); break;
                    case "group_add": Vault.AddGroup(vault, user, S(o, "group")); results.Add("ok"); break;
                    case "group_remove": Vault.RemoveGroup(vault, user, S(o, "group")); results.Add("ok"); break;
                    case "user_set": Vault.SetUser(vault, user, new VaultUser { Name = S(o, "target"), FullName = S(o, "fullName"), Admin = B(o, "admin"), Groups = Vault.A(o, "groups").Select(g => (string)g).ToList() }); results.Add("ok"); break;
                    case "user_remove": Vault.RemoveUser(vault, user, S(o, "target")); results.Add("ok"); break;
                    case "users": vault = Vault.Open(vaultDir); results.Add(Vault.Users(vault).Select(u => (object)new Dictionary<string, object> { { "name", u.Name }, { "admin", u.Admin }, { "groups", u.Groups.Cast<object>().ToArray() } }).ToArray()); break;
                    case "access_set": Vault.SetAccess(vault, user, S(o, "project"), S(o, "principal"), S(o, "level")); results.Add("ok"); break;
                    case "access":
                    {
                        vault = Vault.Open(vaultDir);
                        var a = Vault.AccessOf(vault, user, S(o, "project"));
                        results.Add(new Dictionary<string, object> { { "level", a.Level }, { "admin", a.Admin }, { "why", a.Why } });
                        break;
                    }
                    case "note": Vault.AddNote(vault, user, name, S(o, "text")); results.Add("ok"); break;
                    case "where_used": vault = Vault.Open(vaultDir); results.Add(Vault.WhereUsed(vault, name).Cast<object>().ToArray()); break;
                    case "delete": results.Add(Path.GetFileName(Path.GetDirectoryName(Vault.DeleteItem(vault, user, name)))); break;
                    case "next_label": vault = Vault.Open(vaultDir); results.Add(Vault.NextLabel(Vault.ReadItem(vault, name), B(o, "major"))); break;
                    case "file_at": vault = Vault.Open(vaultDir); results.Add(File.ReadAllText(Vault.FileAtRevision(vault, Vault.ReadItem(vault, name), S(o, "kind"), Vault.I(o, "rev")))); break;
                    case "seal":
                    {
                        vault = Vault.Open(vaultDir);
                        DateTime since;
                        bool some = DateTime.TryParse(S(o, "since"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out since);
                        results.Add(Vault.Seal(vault, some ? (DateTime?)since : null));
                        break;
                    }
                    case "attach_drawing":
                    {
                        vault = Vault.Open(vaultDir);
                        var done = Vault.AttachDrawing(vault, name, S(o, "path"), work, user, S(o, "note"), B(o, "keep"));
                        results.Add(new Dictionary<string, object> { { "rev", done.Key }, { "changed", done.Value.Cast<object>().ToArray() } });
                        break;
                    }
                    case "place_exports":
                    {
                        Func<string, Dictionary<string, Dictionary<string, string>>> two = k =>
                        {
                            if (!o.ContainsKey(k) || D(o[k]) == null) return null;
                            var d = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                            foreach (var kv in D(o[k])) d[kv.Key] = D(kv.Value).ToDictionary(f => f.Key, f => Convert.ToString(f.Value));
                            return d;
                        };
                        Dictionary<string, string> sources = null;
                        if (o.ContainsKey("sources") && D(o["sources"]) != null) sources = D(o["sources"]).ToDictionary(f => f.Key, f => Convert.ToString(f.Value), StringComparer.OrdinalIgnoreCase);
                        var done = Vault.PlaceExports(vault, work, two("files"), two("sigs"), !B(o, "fresh"), sources);
                        results.Add(new Dictionary<string, object>
                        {
                            { "placed", done.Placed.Cast<object>().ToArray() }, { "kept", done.Kept.Cast<object>().ToArray() }, { "failed", done.Failed.Cast<object>().ToArray() },
                            { "same", done.Same }, { "elsewhere", done.Elsewhere.Cast<object>().ToArray() },
                        });
                        break;
                    }
                    case "sent":
                        vault = Vault.Open(vaultDir);
                        results.Add(Vault.SentExports(vault, work, name).Select(e => (object)new Dictionary<string, object> { { "kind", e.Kind }, { "file", e.File } }).ToArray());
                        break;
                    case "checkin_sent":
                    {
                        var done = Vault.CheckinWorkWithSent(vault, name, work, user, S(o, "note"), B(o, "keep"));
                        results.Add(done.Value.Count > 0
                            ? new Dictionary<string, object> { { "rev", done.Key }, { "changed", done.Value.Cast<object>().ToArray() } }
                            : new Dictionary<string, object> { { "rev", done.Key }, { "unchanged", true } });
                        break;
                    }
                    case "preview_path": vault = Vault.Open(vaultDir); results.Add(Vault.PreviewPath(vault, name)); break;
                    case "picture_file":
                    {
                        vault = Vault.Open(vaultDir);
                        var rec = Vault.ReadItem(vault, name);
                        results.Add(Vault.PictureFile(vault, rec, o.ContainsKey("rev") ? Vault.I(o, "rev") : Vault.I(rec, "rev"), B(o, "drawing")));
                        break;
                    }
                    default: results.Add(new Dictionary<string, object> { { "error", "unknown op" } }); break;
                }
            }
            catch (VaultException ex) { results.Add(new Dictionary<string, object> { { "error", ex.Message } }); }
        }
        Console.Out.Write(ser.Serialize(results));
        return 0;
    }
}
