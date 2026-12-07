// The vault's administration, the way SolidWorks Workgroup PDM had it: PROJECTS (folders in the vault view - every
// document sits in one), USERS and GROUPS, and what each of them may do in a project (nothing / read / write).
// Plus what belongs to a document besides its files: the revision as people read it (A-01, A-02, B-01), notes,
// moving to another project, deleting.
//
//   vault.json   "projects": { "Stands/Holders": { "description": "" }, ... }          paths with "/"
//                "admin": { "users":  { "<name, lower case>": { "name", "fullName", "admin", "groups": [...] } },
//                           "groups": [ "Design", ... ],
//                           "access": { "<project path, '' = the whole vault>": { "*" | "g:<group>" | "u:<user>": "none"|"read"|"write" } } }
//   item.json    "project": "Stands/Holders"      "notes": [ { "at", "by", "text" } ]
//                history entries may carry "major": true (that revision starts the next letter)
//
// Who is who: the Windows user name. Until the first user is added, everyone administers the vault (a fresh vault
// must be usable). After that: an administrator may do everything; for the others a project says none / read / write
// / manage for the person, for a group or for everyone; a project that says nothing follows the project above it;
// when nothing says anything, a listed user reads and a person who is not listed sees nothing.
//   read    sees and opens          write   also takes ownership, checks in, adds documents, moves them between projects
//   manage  also makes, renames, moves and deletes the PROJECTS inside that project (a project manager); "manage"
//           on the whole vault covers the top projects. Users, groups and access itself stay with the administrator.
//
// These rules are kept by the programs that work with the vault. They are not a lock on the folder itself: whoever
// can write to the folder with Windows Explorer can change it. Real protection is the folder's own Windows rights.
//
// No SolidWorks types here: the SolidWorks add-in and the Connector (the administration window) share this file.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RouteFab.SolidWorks
{
    public sealed class VaultAccess
    {
        /// <summary>none | read | write | manage</summary>
        public string Level = "none";
        /// <summary>Where that comes from, in words a person can be shown ("Explain access").</summary>
        public string Why = "";
        public bool Admin;
        public bool CanRead { get { return Level != "none"; } }
        public bool CanWrite { get { return Level == "write" || Level == "manage"; } }
        /// <summary>May make, rename, move and delete the projects inside this one (a project manager, or an administrator).</summary>
        public bool CanManage { get { return Admin || Level == "manage"; } }
    }

    public sealed class VaultUser
    {
        public string Name = "", FullName = "";
        public bool Admin;
        public List<string> Groups = new List<string>();
    }

    public static partial class Vault
    {
        public static readonly string[] Levels = { "none", "read", "write", "manage" };
        public static bool B(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v; }
        static Dictionary<string, object> Sub(Dictionary<string, object> d, string key, bool create = false)
        {
            object v;
            var s = d != null && d.TryGetValue(key, out v) ? D(v) : null;
            if (s == null)
            {
                s = new Dictionary<string, object>();
                if (create && d != null) d[key] = s;
            }
            return s;
        }
        static Dictionary<string, object> AdminOf(VaultRef vault, bool create = false) { return Sub(vault.Index, "admin", create); }

        // ---------------- projects ----------------
        /// <summary>"  A \ b / " -> "A/b"; refuses names Windows or the tree could not show.</summary>
        public static string NormProject(string path)
        {
            var parts = (path ?? "").Split('/', '\\').Select(p => Regex.Replace(p.Trim(), @"\s+", " ")).Where(p => p != "").ToList();
            foreach (var p in parts)
                if (Regex.IsMatch(p, "[<>:\"|?*\\x00-\\x1f]") || p.Length > 80) throw new VaultException("\"" + p + "\" cannot be a project name");
            return string.Join("/", parts);
        }
        public static string ParentProject(string path) { int i = (path ?? "").LastIndexOf('/'); return i < 0 ? "" : path.Substring(0, i); }
        public static string LeafProject(string path) { int i = (path ?? "").LastIndexOf('/'); return i < 0 ? path ?? "" : path.Substring(i + 1); }

        /// <summary>Every project as a path, parents before children, sorted by name.</summary>
        public static List<string> Projects(VaultRef vault)
        {
            return Sub(vault.Index, "projects").Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        public static string ProjectDescription(VaultRef vault, string path) { return S(Sub(Sub(vault.Index, "projects"), path), "description"); }
        /// <summary>The project as the vault spells it, or "" for none; a project that does not exist is refused.</summary>
        static string ExistingProject(VaultRef vault, string path)
        {
            string wanted = NormProject(path);
            if (wanted == "") return "";
            string found = Projects(vault).FirstOrDefault(p => string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase));
            if (found == null) throw new VaultException("there is no project \"" + wanted + "\" in the vault");
            return found;
        }

        /// <summary>Makes the project (and the projects above it that are missing). Needs "manage" in the project it
        /// goes into (the whole vault for a top project), or an administrator.</summary>
        public static string AddProject(VaultRef vault, string by, string path, string description = "")
        {
            string wanted = NormProject(path);
            if (wanted == "") throw new VaultException("a project needs a name");
            return Locked(vault, by, () =>
            {
                var projects = Sub(vault.Index, "projects", true);
                string made = "";
                string walk = "";
                foreach (var part in wanted.Split('/'))
                {
                    string next = walk == "" ? part : walk + "/" + part;
                    string have = projects.Keys.FirstOrDefault(p => string.Equals(p, next, StringComparison.OrdinalIgnoreCase));
                    if (have == null)
                    {
                        // asked once, where the first new project goes: what is made under it follows it
                        if (made == "") RequireManage(vault, by, walk);
                        projects[next] = new Dictionary<string, object> { { "description", "" } }; have = next; made = next;
                    }
                    walk = have;
                }
                if (made == "" && (description ?? "") == "") throw new VaultException("the project \"" + walk + "\" is there already");
                if (made == "") RequireManage(vault, by, ParentProject(walk));
                if ((description ?? "") != "") D(projects[walk])["description"] = description;
                WriteIndex(vault, NowIso());
                return walk;
            });
        }

        /// <summary>A new name or a new place for a project; its sub-projects, documents and access settings follow.
        /// Needs "manage" where the project is and where it goes (or an administrator).</summary>
        public static void RenameProject(VaultRef vault, string by, string from, string to)
        {
            string target = NormProject(to);
            if (target == "") throw new VaultException("a project needs a name");
            Locked(vault, by, () =>
            {
                string old = ExistingProject(vault, from);
                if (old == "") throw new VaultException("pick a project");
                RequireManage(vault, by, ParentProject(old));
                if (!string.Equals(ParentProject(target), ParentProject(old), StringComparison.OrdinalIgnoreCase)) RequireManage(vault, by, ParentProject(target));
                if (target.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase)) throw new VaultException("a project cannot be moved into itself");
                var projects = Sub(vault.Index, "projects", true);
                if (projects.Keys.Any(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase) && !string.Equals(p, old, StringComparison.OrdinalIgnoreCase)))
                    throw new VaultException("the project \"" + target + "\" is there already");
                string parent = ParentProject(target);
                if (parent != "" && !projects.Keys.Any(p => string.Equals(p, parent, StringComparison.OrdinalIgnoreCase))) throw new VaultException("there is no project \"" + parent + "\" to put it in");
                Func<string, string> moved = p => p.Length == old.Length ? target : target + p.Substring(old.Length);
                Func<string, bool> inside = p => string.Equals(p, old, StringComparison.OrdinalIgnoreCase) || p.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase);
                foreach (var p in projects.Keys.Where(inside).ToList()) { var v = projects[p]; projects.Remove(p); projects[moved(p)] = v; }
                var access = Sub(AdminOf(vault), "access");
                foreach (var p in access.Keys.Where(inside).ToList()) { var v = access[p]; access.Remove(p); access[moved(p)] = v; }
                string at = NowIso();
                foreach (var kv in vault.Items.ToList())
                {
                    if (!inside(S(D(kv.Value), "project"))) continue;
                    var record = ReadItem(vault, S(D(kv.Value), "name"));
                    if (record == null) continue;
                    record["project"] = moved(S(record, "project"));
                    string folder = S(D(kv.Value), "dir");
                    WriteJson(Path.Combine(vault.Dir, "items", folder, "item.json"), record);
                    vault.Items[kv.Key] = IndexEntry(record, folder, S(D(kv.Value), "updatedAt"));
                }
                WriteIndex(vault, at);
                return 0;
            });
        }

        /// <summary>Only an empty project can go: no documents, no projects inside.</summary>
        public static void DeleteProject(VaultRef vault, string by, string path)
        {
            Locked(vault, by, () =>
            {
                string old = ExistingProject(vault, path);
                if (old == "") throw new VaultException("pick a project");
                RequireManage(vault, by, ParentProject(old));
                var projects = Sub(vault.Index, "projects", true);
                if (projects.Keys.Any(p => p.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase))) throw new VaultException("\"" + old + "\" has projects inside; delete or move them first");
                int docs = vault.Items.Values.Count(v => string.Equals(S(D(v), "project"), old, StringComparison.OrdinalIgnoreCase));
                if (docs > 0) throw new VaultException("\"" + old + "\" holds " + docs + " document" + (docs == 1 ? "" : "s") + "; move them to another project first");
                projects.Remove(old);
                Sub(AdminOf(vault), "access").Remove(old);
                WriteIndex(vault, NowIso());
                return 0;
            });
        }

        /// <summary>Moves a document to another project ("" = out of every project). Needs write in both.</summary>
        public static void ChangeProject(VaultRef vault, string by, string name, string project)
        {
            Locked(vault, by, () =>
            {
                var record = MustHave(vault, name);
                string target = ExistingProject(vault, project);
                if (OwnerDict(record) != null && S(OwnerDict(record), "user") != by) throw OwnedBy(record);
                RequireWrite(vault, by, record, "move");
                var there = AccessOf(vault, by, target);
                if (!there.CanWrite) throw new VaultException(by + " may not put documents into " + Where(target) + ": " + there.Why);
                if (target != "") record["project"] = target; else record.Remove("project");
                WriteRecord(vault, record, NowIso());
                return 0;
            });
        }

        // ---------------- users, groups, access ----------------
        public static List<VaultUser> Users(VaultRef vault)
        {
            var list = new List<VaultUser>();
            foreach (var kv in Sub(AdminOf(vault), "users"))
            {
                var u = D(kv.Value);
                if (u == null) continue;
                list.Add(new VaultUser { Name = S(u, "name") == "" ? kv.Key : S(u, "name"), FullName = S(u, "fullName"), Admin = B(u, "admin"), Groups = A(u, "groups").Select(g => Convert.ToString(g)).ToList() });
            }
            return list.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        public static List<string> Groups(VaultRef vault) { return A(AdminOf(vault), "groups").Select(g => Convert.ToString(g)).OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList(); }
        public static bool IsAdmin(VaultRef vault, string user) { return AccessOf(vault, user, "").Admin; }
        static string UserKey(string name) { return (name ?? "").Trim().ToLowerInvariant(); }

        static void RequireAdmin(VaultRef vault, string by)
        {
            if (!AccessOf(vault, by, "").Admin) throw new VaultException("only an administrator of the vault can do that (" + by + " is not one)");
        }
        /// <summary>Projects are made and changed by whoever manages the project they sit in ("" = the top of the vault).</summary>
        static void RequireManage(VaultRef vault, string by, string parent)
        {
            var a = AccessOf(vault, by, parent);
            if (!a.CanManage) throw new VaultException(by + " may not make or change projects in " + Where(parent) + ": " + a.Why + " (that takes \"manage\" there, or an administrator)");
        }
        /// <summary>May this person make a project inside that one ("" = at the top)? For the windows, to grey out what would be refused.</summary>
        public static bool CanManageIn(VaultRef vault, string user, string parent) { return AccessOf(vault, user, parent ?? "").CanManage; }
        static void RequireWrite(VaultRef vault, string user, Dictionary<string, object> record, string what)
        {
            var a = AccessOf(vault, user, S(record, "project"));
            if (!a.CanWrite) throw new VaultException(user + " may not " + what + " \"" + S(record, "name") + "\": " + a.Why);
        }
        static void MustKeepAnAdmin(VaultRef vault)
        {
            var users = Sub(AdminOf(vault), "users");
            if (users.Count > 0 && !users.Values.Any(u => B(D(u), "admin"))) throw new VaultException("the vault must keep at least one administrator");
        }

        /// <summary>Adds a user or changes one. The first user ever added becomes an administrator - somebody has to be.</summary>
        public static void SetUser(VaultRef vault, string by, VaultUser user)
        {
            string key = UserKey(user.Name);
            if (key == "") throw new VaultException("a user needs a name (the Windows user name)");
            Locked(vault, by, () =>
            {
                RequireAdmin(vault, by);
                var admin = AdminOf(vault, true);
                var users = Sub(admin, "users", true);
                var groups = Groups(vault);
                foreach (var g in user.Groups) if (!groups.Contains(g, StringComparer.OrdinalIgnoreCase)) throw new VaultException("there is no group \"" + g + "\"");
                // The moment the first user is added, the vault stops being open to everyone: whoever does it stays
                // an administrator, so nobody locks themselves out by adding a colleague first.
                if (users.Count == 0 && UserKey(by) != "" && UserKey(by) != key)
                    users[UserKey(by)] = new Dictionary<string, object> { { "name", by.Trim() }, { "fullName", "" }, { "admin", true }, { "groups", new object[0] } };
                users[key] = new Dictionary<string, object>
                {
                    { "name", user.Name.Trim() }, { "fullName", (user.FullName ?? "").Trim() }, { "admin", user.Admin || users.Count == 0 },
                    { "groups", user.Groups.Select(g => (object)groups.First(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase))).Distinct().ToArray() },
                };
                MustKeepAnAdmin(vault);
                WriteIndex(vault, NowIso());
                return 0;
            });
        }
        public static void RemoveUser(VaultRef vault, string by, string name)
        {
            Locked(vault, by, () =>
            {
                RequireAdmin(vault, by);
                var users = Sub(AdminOf(vault, true), "users", true);
                if (!users.Remove(UserKey(name))) throw new VaultException("\"" + name + "\" is not a user of the vault");
                MustKeepAnAdmin(vault);
                foreach (var entries in Sub(AdminOf(vault), "access").Values) if (D(entries) != null) D(entries).Remove("u:" + UserKey(name));
                WriteIndex(vault, NowIso());
                return 0;
            });
        }
        public static void AddGroup(VaultRef vault, string by, string name)
        {
            name = Regex.Replace((name ?? "").Trim(), @"\s+", " ");
            if (name == "" || name.Contains(":")) throw new VaultException("\"" + name + "\" cannot be a group name");
            Locked(vault, by, () =>
            {
                RequireAdmin(vault, by);
                var groups = Groups(vault);
                if (groups.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new VaultException("the group \"" + name + "\" is there already");
                groups.Add(name);
                AdminOf(vault, true)["groups"] = groups.Cast<object>().ToArray();
                WriteIndex(vault, NowIso());
                return 0;
            });
        }
        public static void RemoveGroup(VaultRef vault, string by, string name)
        {
            Locked(vault, by, () =>
            {
                RequireAdmin(vault, by);
                var groups = Groups(vault);
                string have = groups.FirstOrDefault(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
                if (have == null) throw new VaultException("there is no group \"" + name + "\"");
                groups.Remove(have);
                var admin = AdminOf(vault, true);
                admin["groups"] = groups.Cast<object>().ToArray();
                foreach (var u in Sub(admin, "users").Values) if (D(u) != null) D(u)["groups"] = A(D(u), "groups").Where(g => !string.Equals(Convert.ToString(g), have, StringComparison.OrdinalIgnoreCase)).ToArray();
                foreach (var entries in Sub(admin, "access").Values) if (D(entries) != null) D(entries).Remove("g:" + have);
                WriteIndex(vault, NowIso());
                return 0;
            });
        }

        /// <summary>What a project says for "*" (everyone), "g:group" or "u:user"; project "" = the whole vault.</summary>
        public static Dictionary<string, string> AccessEntries(VaultRef vault, string project)
        {
            return Sub(Sub(AdminOf(vault), "access"), NormProject(project)).ToDictionary(k => k.Key, k => Convert.ToString(k.Value));
        }
        /// <param name="principal">"*" (everyone), "g:group name" or "u:user name"</param>
        /// <param name="level">none | read | write; "" = say nothing here (the project above decides)</param>
        public static void SetAccess(VaultRef vault, string by, string project, string principal, string level)
        {
            level = (level ?? "").Trim().ToLowerInvariant();
            if (level != "" && !Levels.Contains(level)) throw new VaultException("\"" + level + "\" is not none, read, write or manage");
            Locked(vault, by, () =>
            {
                RequireAdmin(vault, by);
                string where = ExistingProject(vault, project);
                string who = (principal ?? "").Trim();
                if (who.StartsWith("u:", StringComparison.OrdinalIgnoreCase))
                {
                    who = "u:" + UserKey(who.Substring(2));
                    if (!Sub(AdminOf(vault), "users").ContainsKey(who.Substring(2))) throw new VaultException("\"" + principal.Substring(2) + "\" is not a user of the vault");
                }
                else if (who.StartsWith("g:", StringComparison.OrdinalIgnoreCase))
                {
                    string g = Groups(vault).FirstOrDefault(x => string.Equals(x, who.Substring(2).Trim(), StringComparison.OrdinalIgnoreCase));
                    if (g == null) throw new VaultException("there is no group \"" + who.Substring(2) + "\"");
                    who = "g:" + g;
                }
                else if (who != "*") throw new VaultException("access is set for everyone (*), a group (g:name) or a user (u:name)");
                var access = Sub(AdminOf(vault, true), "access", true);
                var entries = Sub(access, where, true);
                if (level == "") entries.Remove(who); else entries[who] = level;
                if (entries.Count == 0) access.Remove(where);
                WriteIndex(vault, NowIso());
                return 0;
            });
        }

        static string Where(string project) { return project == "" ? "the whole vault" : "the project \"" + project + "\""; }

        /// <summary>What this person may do in that project, and why (see the top of this file for the rule).</summary>
        public static VaultAccess AccessOf(VaultRef vault, string user, string project)
        {
            var admin = AdminOf(vault);
            var users = Sub(admin, "users");
            if (users.Count == 0) return new VaultAccess { Level = "write", Admin = true, Why = "no users are set up in this vault yet, so everyone administers it" };
            var me = D(users.ContainsKey(UserKey(user)) ? users[UserKey(user)] : null);
            if (me != null && B(me, "admin")) return new VaultAccess { Level = "write", Admin = true, Why = user + " is an administrator of the vault" };
            var groups = A(me, "groups").Select(g => Convert.ToString(g)).ToList();
            var access = Sub(admin, "access");
            for (string p = project ?? ""; ; p = ParentProject(p))
            {
                string have = access.Keys.FirstOrDefault(k => string.Equals(k, p, StringComparison.OrdinalIgnoreCase));
                var entries = have == null ? null : D(access[have]);
                if (entries != null)
                {
                    if (me != null && entries.ContainsKey("u:" + UserKey(user)))
                        return new VaultAccess { Level = S(entries, "u:" + UserKey(user)), Why = "set for " + user + " on " + Where(p) };
                    string best = null, bestGroup = "";
                    foreach (var g in groups)
                    {
                        string level = S(entries, "g:" + g);
                        if (level != "" && (best == null || Array.IndexOf(Levels, level) > Array.IndexOf(Levels, best))) { best = level; bestGroup = g; }
                    }
                    if (best != null) return new VaultAccess { Level = best, Why = "set for the group \"" + bestGroup + "\" on " + Where(p) };
                    if (me != null && entries.ContainsKey("*")) return new VaultAccess { Level = S(entries, "*"), Why = "set for everyone on " + Where(p) };
                }
                if (p == "") break;
            }
            if (me == null) return new VaultAccess { Level = "none", Why = user + " is not a user of this vault (an administrator adds users in the Connector)" };
            return new VaultAccess { Level = "read", Why = "nothing is set for " + user + " here, and a user reads by default" };
        }

        /// <summary>A project shows in the tree when the person may read it or something inside it.</summary>
        static bool SeesProject(VaultRef vault, string user, string project)
        {
            if (AccessOf(vault, user, project).CanRead) return true;
            return Projects(vault).Any(p => p.StartsWith(project + "/", StringComparison.OrdinalIgnoreCase) && AccessOf(vault, user, p).CanRead);
        }

        // ---------------- revisions as people read them ----------------
        /// <summary>A-01, A-02 ... and, when a revision was marked as the next letter, B-01. Counted from the history.</summary>
        public static string LabelAt(Dictionary<string, object> record, int rev)
        {
            int major = 0, minor = 0;
            foreach (var h in A(record, "history"))
            {
                if (I(D(h), "rev") > rev) break;
                if (B(D(h), "major") && minor > 0) { major++; minor = 1; } else minor++;
            }
            if (minor == 0) minor = 1;
            string letter = major < 26 ? ((char)('A' + major)).ToString() : "Z" + (major - 25).ToString(CultureInfo.InvariantCulture);
            return letter + "-" + minor.ToString("00", CultureInfo.InvariantCulture);
        }
        /// <summary>What the next check-in would be called: the next number, or the next letter.</summary>
        public static string NextLabel(Dictionary<string, object> record, bool major)
        {
            if (record == null) return "A-01";
            var next = new Dictionary<string, object>(record);
            var history = A(record, "history");
            var entry = new Dictionary<string, object> { { "rev", I(record, "rev") + 1 } };
            if (major) entry["major"] = true;
            history.Add(entry);
            next["history"] = history.ToArray();
            return LabelAt(next, I(record, "rev") + 1);
        }

        /// <summary>Where the saved picture of a document is kept: one file in its folder, beside the revisions. It is
        /// not a file of a revision - only what the vault window shows for a document that has no SolidWorks file of its
        /// own (a library part: many sizes live in one file, so the vault keeps none of them).</summary>
        public static string PreviewPath(VaultRef vault, string name)
        {
            object e;
            string dir = vault.Items.TryGetValue(KeyOf(name), out e) && D(e) != null && S(D(e), "dir") != "" ? S(D(e), "dir") : DirOf(name);
            return Path.Combine(vault.Dir, "items", dir, "preview.png");
        }

        /// <summary>The file whose picture stands for the document at a revision: its SolidWorks file (the drawing when
        /// the drawing is asked for), else the saved picture of a document with no file of its own, else "".</summary>
        public static string PictureFile(VaultRef vault, Dictionary<string, object> record, int rev, bool drawing)
        {
            if (record == null) return "";
            string path = FileAtRevision(vault, record, drawing ? "drw" : "cad", rev);
            if (path == "") path = FileAtRevision(vault, record, drawing ? "cad" : "drw", rev);
            if (path != "") return path;
            string saved = PreviewPath(vault, S(record, "name"));
            return File.Exists(saved) ? saved : "";
        }

        /// <summary>The file of that kind as it was at a revision (for looking at an older one), or "".</summary>
        public static string FileAtRevision(VaultRef vault, Dictionary<string, object> record, string kind, int rev)
        {
            var f = record == null ? null : D(FileOf(record, kind));
            if (f == null) return "";
            string dir = Path.Combine(vault.Dir, "items", DirOf(S(record, "name")));
            for (int r = Math.Min(rev, I(f, "rev")); r >= 1; r--)
            {
                string p = Path.Combine(dir, RevDir(r), S(f, "name"));
                if (File.Exists(p)) return p;
            }
            return "";
        }

        /// <summary>Copies the files a document had at a revision into a folder of their own - not the working folder,
        /// whose copies are always the newest files. The copies are read-only: they are an older revision to look at
        /// and to open, not work to check in. A copy somebody made writable and changed is left as it is ("kept").</summary>
        public static List<VaultCopy> CopyAtRevision(VaultRef vault, string name, int rev, string folder, string user, IEnumerable<string> kinds)
        {
            var record = MustHave(vault, name);
            if (!AccessOf(vault, user, S(record, "project")).CanRead) throw new VaultException(user + " may not open \"" + S(record, "name") + "\": " + AccessOf(vault, user, S(record, "project")).Why);
            Directory.CreateDirectory(folder);
            var result = new List<VaultCopy>();
            foreach (var kind in kinds)
            {
                string src = FileAtRevision(vault, record, kind, rev);
                if (src == "") continue;
                string dest = Path.Combine(folder, Path.GetFileName(src));
                string state = "copied";
                if (File.Exists(dest))
                {
                    bool readOnly = (File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0;
                    state = Sha1File(dest) == Sha1File(src) ? "current" : readOnly ? "replaced" : "kept";
                }
                if (state == "copied" || state == "replaced") { CopyOver(src, dest); SetWritable(dest, false); }
                result.Add(new VaultCopy { Kind = kind, Path = dest, State = state, Writable = false });
            }
            return result;
        }

        /// <summary>Shows an older revision in the working folder itself: the files a document had at that revision
        /// are put there read-only - to look at, and so that an assembly opened from the working folder shows that
        /// revision. A copy there is replaced only when it is not somebody's work: it is read-only, or it is the
        /// vault's newest file, or the untouched copy the vault put there. A changed copy the vault does not have is
        /// left as it is ("kept"). The working folder remembers which revision the copy is of, so it is an old copy
        /// there and not work to check in; the ordinary open brings the newest file back.</summary>
        /// <param name="chosen">the person picked that revision (it may be checked in as the newest again); false = it
        /// was put there for them, for an assembly to show it - that is only an old copy</param>
        public static List<VaultCopy> ShowOlderRevision(VaultRef vault, string name, int rev, string workDir, string user, IEnumerable<string> kinds, bool chosen = false)
        {
            var record = MustHave(vault, name);
            if (!AccessOf(vault, user, S(record, "project")).CanRead) throw new VaultException(user + " may not open \"" + S(record, "name") + "\": " + AccessOf(vault, user, S(record, "project")).Why);
            Directory.CreateDirectory(workDir);
            var work = ReadWork(workDir);
            string at = NowIso();
            var result = new List<VaultCopy>();
            foreach (var kind in kinds)
            {
                string src = FileAtRevision(vault, record, kind, rev);
                if (src == "") continue;
                string fileName = Path.GetFileName(src);
                string dest = Path.Combine(workDir, fileName);
                string wanted = Sha1File(src);
                var known = Known(work, fileName);
                string state = "copied";
                bool writable = false;
                if (File.Exists(dest))
                {
                    string digest = Sha1File(dest);
                    bool readOnly = (File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0;
                    if (digest == wanted) { state = "current"; writable = !readOnly; }   // the owner's own copy of that revision stays as it is
                    else if (readOnly || HasSameFile(record, kind, dest) || (known != null && digest == S(known, "sha1"))) state = "replaced";
                    else { state = "kept"; writable = true; }
                }
                if (state == "copied" || state == "replaced") { CopyOver(src, dest); SetWritable(dest, false); }
                bool same = known != null && I(known, "rev") == rev && S(known, "sha1") == wanted;
                bool older = chosen || (same && B(known, "older"));   // what the person chose stays chosen
                if (state != "kept" && (!same || older != B(known, "older")))
                {
                    var entry = new Dictionary<string, object> { { "item", S(record, "name") }, { "key", S(record, "key") }, { "kind", kind }, { "rev", rev }, { "sha1", wanted }, { "at", at } };
                    if (older) entry["older"] = true;
                    D(work["files"])[fileName.ToLowerInvariant()] = entry;
                }
                result.Add(new VaultCopy { Kind = kind, Path = dest, State = state, Writable = writable });
            }
            WriteWork(workDir, work);
            return result;
        }

        /// <summary>The older revision the working copy of that file is of, when the person chose it on purpose
        /// (opened it, or went back to it); 0 = the copy is not such a one.</summary>
        public static int OlderCopyRevision(string workDir, string fileName)
        {
            if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(workDir)) return 0;
            var known = Known(ReadWork(workDir), fileName);
            return known != null && B(known, "older") ? I(known, "rev") : 0;
        }

        /// <summary>How the working copy of a document's file stands against the vault: none (no copy) | current (the
        /// vault's newest file) | older (an older revision the person chose on purpose, changed or not) | stale (made
        /// from a revision the vault has moved on from - an old copy, not chosen) | work (changed, made from the newest).</summary>
        public static string CopyStand(VaultRef vault, string name, string kind, string workDir)
        {
            var record = ReadItem(vault, name);
            var f = record == null ? null : D(FileOf(record, kind));
            if (f == null || string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) return "none";
            string dest = Path.Combine(workDir, S(f, "name"));
            if (!File.Exists(dest)) return "none";
            if (Sha1File(dest) == S(f, "sha1")) return "current";
            var known = Known(ReadWork(workDir), S(f, "name"));
            if (known == null) return "work";
            if (B(known, "older")) return "older";
            return I(known, "rev") < I(f, "rev") ? "stale" : "work";
        }

        /// <summary>Going back to an older revision: the files the document had at that revision become the working
        /// copy of its owner, writable. Checked in, they are the next revision - the newest again - and the revisions
        /// after it stay in the history. Used when a document saved in a newer release of the CAD program has to be
        /// worked on with the older release again.
        /// A copy of the working folder is replaced only when it is not somebody's work: it is read-only, or it is
        /// the vault's newest file, or the untouched copy the vault put there. Work done on the older revision after
        /// going back is kept. Any other changed copy stops it - the vault does not have that file.</summary>
        public static List<VaultCopy> TakeOlderRevision(VaultRef vault, string name, int rev, string workDir, string user, IEnumerable<string> kinds = null)
        {
            var record = MustHave(vault, name);
            if (OwnerDict(record) == null || S(OwnerDict(record), "user") != user) throw new VaultException("take ownership of \"" + S(record, "name") + "\" before going back to an older revision of it");
            Directory.CreateDirectory(workDir);
            var work = ReadWork(workDir);
            string at = NowIso();
            var plan = new List<KeyValuePair<VaultCopy, string>>();
            foreach (var kind in kinds ?? new[] { "cad", "drw" })
            {
                string src = FileAtRevision(vault, record, kind, rev);
                if (src == "") continue;
                string fileName = Path.GetFileName(src);
                string dest = Path.Combine(workDir, fileName);
                string wanted = Sha1File(src);
                var known = Known(work, fileName);
                string state = "copied";
                if (File.Exists(dest))
                {
                    string digest = Sha1File(dest);
                    bool readOnly = (File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0;
                    if (digest == wanted) state = "current";
                    else if (known != null && I(known, "rev") == rev && !readOnly) state = "kept";   // work on the older revision, done after going back
                    else if (readOnly || HasSameFile(record, kind, dest) || (known != null && digest == S(known, "sha1"))) state = "replaced";
                    else throw new VaultException("the working folder holds a changed copy of \"" + fileName + "\" that the vault does not have; check it in or move it away first");
                }
                plan.Add(new KeyValuePair<VaultCopy, string>(new VaultCopy { Kind = kind, Path = dest, State = state, Writable = true }, src));
            }
            // nothing is written before every file is known to be replaceable
            foreach (var step in plan)
            {
                var copy = step.Key;
                if (copy.State == "copied" || copy.State == "replaced") CopyOver(step.Value, copy.Path);
                SetWritable(copy.Path, true);
                if (copy.State != "kept")
                    D(work["files"])[Path.GetFileName(copy.Path).ToLowerInvariant()] = new Dictionary<string, object> { { "item", S(record, "name") }, { "key", S(record, "key") }, { "kind", copy.Kind }, { "rev", rev }, { "sha1", Sha1File(step.Value) }, { "at", at }, { "older", true } };
            }
            WriteWork(workDir, work);
            return plan.Select(s => s.Key).ToList();
        }

        /// <summary>Is this file on the disk the very file the vault holds for that kind? (false when the vault has none)</summary>
        public static bool HasSameFile(Dictionary<string, object> record, string kind, string path)
        {
            var f = record == null ? null : D(FileOf(record, kind));
            if (f == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            return Sha1File(path) == S(f, "sha1");
        }

        /// <summary>The files of every revision are read-only: a revision is never changed, the next check-in makes the
        /// next one. A sync program can drop that mark from a new file a few seconds after it is written (Synology Drive
        /// does, when it uploads the file); this puts it back. The records (item.json) are not revision files and stay
        /// writable.</summary>
        /// <param name="sinceUtc">only documents changed since then; null = every document</param>
        /// <returns>how many files were marked</returns>
        public static int Seal(VaultRef vault, DateTime? sinceUtc = null)
        {
            int marked = 0;
            foreach (var kv in vault.Items)
            {
                var entry = D(kv.Value);
                if (sinceUtc != null)
                {
                    DateTime at;
                    if (DateTime.TryParse(S(entry, "updatedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out at) && at < sinceUtc.Value) continue;
                }
                string dir = Path.Combine(vault.Dir, "items", S(entry, "dir") != "" ? S(entry, "dir") : DirOf(S(entry, "name")));
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var rev in new DirectoryInfo(dir).GetDirectories("r*"))
                    {
                        if (!Regex.IsMatch(rev.Name, @"^r\d+$")) continue;
                        foreach (var f in rev.GetFiles())
                        {
                            if ((f.Attributes & FileAttributes.ReadOnly) != 0) continue;
                            f.Attributes = f.Attributes | FileAttributes.ReadOnly;
                            marked++;
                        }
                    }
                }
                catch (IOException) { /* held by another program right now: the next pass marks it */ }
                catch (UnauthorizedAccessException) { /* a person who may only read the vault folder cannot mark anything */ }
            }
            return marked;
        }

        /// <summary>A drawing made after its part or assembly went into the vault: it becomes the drawing of that
        /// document, as its next revision - wherever the drawing file lies and whatever it is called (in the vault it is
        /// named after its document, like every file). A free document is taken for the person for the time of the
        /// check-in; an owner keeps it when <paramref name="keep"/> is set.</summary>
        /// <returns>the revision, and what changed</returns>
        public static KeyValuePair<int, List<string>> AttachDrawing(VaultRef vault, string name, string drawingPath, string workDir, string user,
            string note = "", bool keep = false, string at = null)
        {
            var record = MustHave(vault, name);
            if (string.IsNullOrEmpty(drawingPath) || !File.Exists(drawingPath)) throw new VaultException("the drawing file is not there: " + drawingPath);
            if (OwnerDict(record) != null && S(OwnerDict(record), "user") != user) throw OwnedBy(record);
            RequireWrite(vault, user, record, "give a drawing to");
            if (HasSameFile(record, "drw", drawingPath)) throw new VaultException("the vault holds this very drawing of \"" + S(record, "name") + "\" already");
            bool wasFree = OwnerDict(record) == null;
            if (wasFree) TakeOwnership(vault, S(record, "name"), user, workDir, at);
            try
            {
                return CheckinWorkWithSent(vault, S(record, "name"), workDir, user, note, keep, new Dictionary<string, string> { { "drw", drawingPath } }, null, false, null, null, at);
            }
            catch
            {
                if (wasFree) try { ReleaseOwnership(vault, S(record, "name"), user, false, workDir, at); } catch (VaultException) { /* the first refusal is the one to tell */ }
                throw;
            }
        }

        static string DescriptionOf(Dictionary<string, object> record)
        {
            var item = D(record["item"]);
            string d = S(item, "description");
            if (d != "") return d;
            var props = Sub(item, "properties");
            foreach (var k in new[] { "Description", "Aprašymas", "Pavadinimas", "Title" })
            {
                string have = props.Keys.FirstOrDefault(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase));
                if (have != null && Convert.ToString(props[have]) != "") return Convert.ToString(props[have]);
            }
            return "";
        }

        // ---------------- notes, where used, delete ----------------
        /// <summary>A note on a document: who, when, what. No new revision. Anyone who may read the document may add one.</summary>
        public static void AddNote(VaultRef vault, string by, string name, string text)
        {
            text = (text ?? "").Trim();
            if (text == "") throw new VaultException("the note is empty");
            Locked(vault, by, () =>
            {
                var record = MustHave(vault, name);
                var a = AccessOf(vault, by, S(record, "project"));
                if (!a.CanRead) throw new VaultException(by + " may not see \"" + S(record, "name") + "\": " + a.Why);
                string at = NowIso();
                var notes = A(record, "notes");
                notes.Add(new Dictionary<string, object> { { "at", at }, { "by", by ?? "" }, { "text", text } });
                record["notes"] = notes.ToArray();
                WriteRecord(vault, record, at);
                return 0;
            });
        }

        /// <summary>Names of the assemblies that hold this document directly.</summary>
        public static List<string> WhereUsed(VaultRef vault, string name)
        {
            string key = KeyOf(name);
            var used = new List<string>();
            foreach (var kv in vault.Items)
            {
                if (I(D(kv.Value), "children") <= 0) continue;
                var parent = ReadItem(vault, S(D(kv.Value), "name"));
                if (parent != null && A(parent, "children").Any(c => S(D(c), "key") == key)) used.Add(S(parent, "name"));
            }
            return used.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Takes a document out of the vault. Nothing is destroyed: its folder, with every revision, moves to
        /// &lt;vault&gt;\deleted\. Administrators only; refused while an assembly in the vault still holds it.</summary>
        /// <returns>where the folder went</returns>
        public static string DeleteItem(VaultRef vault, string by, string name)
        {
            return Locked(vault, by, () =>
            {
                RequireAdmin(vault, by);
                var record = MustHave(vault, name);
                if (OwnerDict(record) != null && S(OwnerDict(record), "user") != by) throw OwnedBy(record);
                var used = WhereUsed(vault, name);
                if (used.Count > 0) throw new VaultException("\"" + S(record, "name") + "\" is used in " + string.Join(", ", used.Take(5)) + (used.Count > 5 ? " and " + (used.Count - 5) + " more" : "") + "; it stays while they hold it");
                string key = S(record, "key");
                string folder = S(D(vault.Items[key]), "dir");
                string at = NowIso();
                string bin = Path.Combine(vault.Dir, "deleted");
                Directory.CreateDirectory(bin);
                string dest = Path.Combine(bin, folder + " " + Stamp(at));
                Directory.Move(Path.Combine(vault.Dir, "items", folder), dest);
                vault.Items.Remove(key);
                WriteIndex(vault, at);
                return dest;
            });
        }

        // ---------------- the exports of a send ----------------
        // "Send to RouteFab" makes the newest files in the working folder; the vault gets a new
        // revision only when the person checks in. So a send writes its exports (STEP, flat pattern DXF, drawing PDF)
        // into the working folder under the names the vault uses, and notes there which files it wrote ("sent" in
        // .vault-work.json). A check-in takes those files with the document, as one revision.
        const string SentKey = "sent";
        static Dictionary<string, object> SentOf(Dictionary<string, object> work, bool create)
        {
            object v;
            var d = work.TryGetValue(SentKey, out v) ? D(v) : null;
            if (d == null && create) work[SentKey] = d = new Dictionary<string, object>();
            return d;
        }

        /// <summary>Writes what a send has exported into the working folder. Nothing in the vault changes.
        /// A document the vault does not hold gets its exports only when its own file lies in the working folder.
        /// The file of that name already there is overwritten when a send wrote it, when it is a copy from the vault,
        /// or when it is older than the export; any other file that is newer than the export is left and named.
        /// "The same model" is told by the signature the add-in gives the model it exported from: SolidWorks writes
        /// other bytes each time it exports an unchanged model, and such a file is not written again.</summary>
        /// <param name="files">document name -> (step | dxf | pdf -> path of the exported file)</param>
        /// <param name="sigs">document name -> (kind -> signature of what the file was exported from; "" or nothing = unknown, the bytes decide)</param>
        /// <param name="trustSigs">false = the person asked for everything to be exported again: the bytes decide</param>
        /// <param name="sources">document name -> path of its own SolidWorks file</param>
        public static VaultPlaced PlaceExports(VaultRef vault, string workDir, IDictionary<string, Dictionary<string, string>> files,
            IDictionary<string, Dictionary<string, string>> sigs = null, bool trustSigs = true, IDictionary<string, string> sources = null, string at = null)
        {
            var result = new VaultPlaced();
            if (files == null || string.IsNullOrEmpty(workDir)) return result;
            at = at ?? NowIso();
            string workFull = Path.GetFullPath(workDir).TrimEnd('\\', '/');
            Dictionary<string, object> work = null;   // read when first needed: a send of documents kept elsewhere leaves the folder alone
            bool wrote = false;
            foreach (var name in files.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                var record = ReadItem(vault, name);
                string source = null;
                bool here = sources != null && sources.TryGetValue(name, out source) && !string.IsNullOrEmpty(source)
                    && string.Equals((Path.GetDirectoryName(Path.GetFullPath(source)) ?? "").TrimEnd('\\', '/'), workFull, StringComparison.OrdinalIgnoreCase);
                if (record == null && !here) { result.Elsewhere.Add(name); continue; }
                string docName = record != null ? S(record, "name") : name;
                foreach (var kind in ExportKinds)
                {
                    string src;
                    if (files[name] == null || !files[name].TryGetValue(kind, out src) || string.IsNullOrEmpty(src) || !File.Exists(src)) continue;
                    if (work == null) { Directory.CreateDirectory(workDir); work = ReadWork(workDir); }
                    var has = record == null ? null : D(FileOf(record, kind));
                    string fileName = has != null ? S(has, "name") : DirOf(docName) + "." + kind;
                    string dest = Path.Combine(workDir, fileName);
                    Dictionary<string, string> ofName;
                    string sig = null;
                    if (sigs != null && sigs.TryGetValue(name, out ofName) && ofName != null) ofName.TryGetValue(kind, out sig);
                    sig = sig ?? "";
                    var sentAll = SentOf(work, true);
                    object so;
                    var sent = sentAll.TryGetValue(fileName.ToLowerInvariant(), out so) ? D(so) : null;
                    // exported from the very model the vault's file was exported from
                    bool vaultsModel = trustSigs && sig != "" && has != null && S(has, "sig") == sig;
                    try
                    {
                        string digest = Sha1File(src);
                        if (File.Exists(dest))
                        {
                            string there = Sha1File(dest);
                            bool isSent = sent != null && there == S(sent, "sha1");
                            if (there != digest)
                            {
                                if (trustSigs && sig != "" && isSent && S(sent, "sig") == sig) { result.Same++; continue; }
                                if (vaultsModel && there == S(has, "sha1")) { result.Same++; continue; }
                                var known = Known(work, fileName);
                                bool isVaults = (has != null && there == S(has, "sha1")) || (known != null && there == S(known, "sha1"));
                                if (!isSent && !isVaults && File.GetLastWriteTimeUtc(dest) > File.GetLastWriteTimeUtc(src)) { result.Kept.Add(fileName); continue; }
                            }
                            else if (isSent && S(sent, "sig") == sig) { result.Same++; continue; }
                        }
                        else if (vaultsModel) { result.Same++; continue; }   // the vault has the export of this very model: nothing new to bring
                        if (!File.Exists(dest) || Sha1File(dest) != digest)
                        {
                            CopyOver(src, dest);
                            SetWritable(dest, true);
                            File.SetLastWriteTimeUtc(dest, DateTime.UtcNow);   // made now, as far as the working folder goes (a reused export keeps an old date)
                            result.Placed.Add(fileName);
                        }
                        else result.Same++;
                        sentAll[fileName.ToLowerInvariant()] = new Dictionary<string, object> { { "item", docName }, { "kind", kind }, { "name", fileName }, { "sha1", digest }, { "sig", sig }, { "forced", !trustSigs }, { "at", at } };
                        wrote = true;
                    }
                    catch (IOException) { result.Failed.Add(fileName); }
                    catch (UnauthorizedAccessException) { result.Failed.Add(fileName); }
                }
            }
            if (wrote) WriteWork(workDir, work);
            return result;
        }

        /// <summary>The exports of a document a send wrote into the working folder that are still as the send wrote
        /// them (a file changed since is no longer the send's: the usual rule of a check-in speaks for it).</summary>
        /// <param name="news">true = only those the vault does not hold yet: another file, of another model</param>
        public static List<VaultSent> SentExports(VaultRef vault, string workDir, string name, bool news = true)
        {
            var result = new List<VaultSent>();
            if (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) return result;
            var sentAll = SentOf(ReadWork(workDir), false);
            if (sentAll == null) return result;
            string key = KeyOf(name);
            var record = ReadItem(vault, name);
            foreach (var kind in ExportKinds)
                foreach (var kv in sentAll)
                {
                    var e = D(kv.Value);
                    if (e == null || S(e, "kind") != kind || KeyOf(S(e, "item")) != key) continue;
                    string path = Path.Combine(workDir, kv.Key);
                    if (!File.Exists(path)) continue;
                    string digest;
                    try { digest = Sha1File(path); }
                    catch (IOException) { continue; }
                    if (digest != S(e, "sha1")) continue;
                    var has = record == null ? null : D(FileOf(record, kind));
                    if (news && has != null && (digest == S(has, "sha1") || (S(e, "sig") != "" && !B(e, "forced") && S(has, "sig") == S(e, "sig")))) continue;
                    result.Add(new VaultSent { Name = record != null ? S(record, "name") : S(e, "item"), Kind = kind, File = S(e, "name") == "" ? kv.Key : S(e, "name"), Path = path, Sha1 = digest, Sig = S(e, "sig") });
                }
            return result;
        }

        /// <summary>Writes down, with the files of the vault that are those very exports, the signature of the model
        /// each was exported from ("sig" in the record of the document) - so the next export of that model, on any
        /// PC, is known to be no news.</summary>
        public static void NoteSent(VaultRef vault, string user, IEnumerable<VaultSent> sent)
        {
            var list = (sent ?? new VaultSent[0]).Where(s => !string.IsNullOrEmpty(s.Sig)).ToList();
            if (list.Count == 0) return;
            Locked(vault, user, () =>
            {
                foreach (var byName in list.GroupBy(s => KeyOf(s.Name)))
                {
                    var record = ReadItem(vault, byName.First().Name);
                    var all = record == null || !record.ContainsKey("files") ? null : D(record["files"]);
                    if (all == null) continue;
                    bool changed = false;
                    foreach (var s in byName)
                    {
                        var f = all.ContainsKey(s.Kind) ? D(all[s.Kind]) : null;
                        if (f == null || S(f, "sha1") != s.Sha1 || S(f, "sig") == s.Sig) continue;
                        f["sig"] = s.Sig;
                        changed = true;
                    }
                    if (changed) WriteRecord(vault, record, NowIso());
                }
                return 0;
            });
        }

        /// <summary>A check-in of a document from the working folder (CheckinWork) that takes the exports of the last
        /// send with it: the document and its STEP / DXF / PDF become one revision.</summary>
        public static KeyValuePair<int, List<string>> CheckinWorkWithSent(VaultRef vault, string name, string workDir, string user, string note = "", bool keep = false,
            Dictionary<string, string> files = null, List<KeyValuePair<string, double>> children = null, bool major = false,
            IEnumerable<string> take = null, List<VaultLeft> left = null, string at = null, string cadVersion = null)
        {
            var all = files == null ? new Dictionary<string, string>() : new Dictionary<string, string>(files);
            foreach (var s in SentExports(vault, workDir, name)) if (!all.ContainsKey(s.Kind)) all[s.Kind] = s.Path;
            var done = CheckinWork(vault, name, workDir, user, note, keep, at, all, children, major, take, left, cadVersion);
            NoteSent(vault, user, SentExports(vault, workDir, name, false));
            return done;
        }

        /// <summary>The name people see for the vault (the top of the tree).</summary>
        public static void SetName(VaultRef vault, string by, string name)
        {
            name = (name ?? "").Trim();
            if (name == "") throw new VaultException("the vault needs a name");
            Locked(vault, by, () => { RequireAdmin(vault, by); vault.Index["name"] = name; WriteIndex(vault, NowIso()); return 0; });
        }
    }
}
