// Files of any kind in the vault: a calculation, a specification, a supplier's PDF, a text file - any file that is
// not made from a model. There are two places for such a file, and the person chooses by what is picked in the tree.
//
// 1. WITH A DOCUMENT (a part or an assembly is picked). The file lies in the document's own folder in the vault
//    (items/<document>/attachments/<file name>) and is listed in its record:
//
//      item.json    "attachments": [ { "name", "bytes", "sha1", "by", "at", "note" } ]
//
//    It belongs to the document's place in the vault, not to its model: adding or removing one leaves the revision
//    and the owner as they are and writes a note (who, when, what). The document is not taken for it - anyone who may
//    write in the document's project adds and removes files, also while another person owns the document. A file
//    added under a name that is already there takes its place. The tools that do not know about added files keep the
//    list untouched when they write the record.
//
// 2. IN A FOLDER (a project is picked). The file is a document of the vault there, like a part or an assembly - with
//    an owner, revisions, a working copy, a history and notes - only it has no model and nothing under it:
//
//      item.json    "item": { "name": "<file name>", "kind": "file" }
//                   "files": { "file": { "name": "<file name>", "rev", "sha1", "bytes" } }
//
//    The rules are the rules of every document: whoever may write in the project puts a new file there; a file that
//    is in the vault is changed by its owner only ("take ownership", then check in the working copy or put a newer
//    file in its place) and each change is the next revision; an administrator takes it out of the vault.
//    Such a file is in the vault under its whole name, extension and all: "plan.pdf" is another document than the
//    part "plan" (the key of a part drops the extensions of CAD files). So that the working folder holds one file of
//    a name, it cannot take the name of a file some document already has, and the other way round.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RouteFab.SolidWorks
{
    public sealed class VaultAttachment
    {
        public string Name = "", By = "", At = "", Note = "";
        public long Bytes;
    }

    public static partial class Vault
    {
        // ---------------- files added to a document ----------------
        const string AttachFolder = "attachments";
        /// <summary>The largest file taken as an attachment.</summary>
        public const long MaxAttachmentBytes = 500L * 1024 * 1024;

        /// <summary>The attachments of a document, in the order they were added.</summary>
        public static List<VaultAttachment> Attachments(Dictionary<string, object> record)
        {
            var list = new List<VaultAttachment>();
            if (record == null) return list;
            foreach (var a in A(record, "attachments"))
            {
                var d = D(a);
                if (d == null || S(d, "name") == "") continue;
                list.Add(new VaultAttachment { Name = S(d, "name"), By = S(d, "by"), At = S(d, "at"), Note = S(d, "note"), Bytes = (long)N(d, "bytes") });
            }
            return list;
        }

        static string AttachDirOf(VaultRef vault, Dictionary<string, object> record)
        {
            object entry;
            vault.Items.TryGetValue(S(record, "key"), out entry);
            string folder = S(D(entry), "dir");
            return Path.Combine(vault.Dir, "items", folder == "" ? DirOf(S(record, "name")) : folder, AttachFolder);
        }

        /// <summary>Full path of an attached file, or "" when the document has no such attachment.</summary>
        public static string AttachmentPath(VaultRef vault, Dictionary<string, object> record, string fileName)
        {
            if (record == null || !Attachments(record).Any(a => string.Equals(a.Name, fileName, StringComparison.OrdinalIgnoreCase))) return "";
            string path = Path.Combine(AttachDirOf(vault, record), fileName);
            return File.Exists(path) ? path : "";
        }

        /// <summary>Adds a file to a document (over an added file of the same name). The person must be allowed to
        /// write in the document's project; the document does not have to be theirs.</summary>
        public static void AddAttachment(VaultRef vault, string by, string name, string sourcePath, string note = "", string at = null)
        {
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) throw new VaultException("the file is not there: " + sourcePath);
            string fileName = Path.GetFileName(sourcePath);
            if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || fileName.StartsWith(".")) throw new VaultException("\"" + fileName + "\" cannot be a file name in the vault");
            long bytes = new FileInfo(sourcePath).Length;
            if (bytes > MaxAttachmentBytes) throw new VaultException("\"" + fileName + "\" is too large to attach (" + (bytes / 1048576) + " MB)");
            at = at ?? NowIso();
            Locked(vault, by, () =>
            {
                var record = MustHave(vault, name);
                RequireWrite(vault, by, record, "add a file to");
                string dir = AttachDirOf(vault, record);
                Directory.CreateDirectory(dir);
                var list = A(record, "attachments");
                var old = list.Select(D).FirstOrDefault(d => d != null && string.Equals(S(d, "name"), fileName, StringComparison.OrdinalIgnoreCase));
                // a file of that name, written another way (case), is the same attachment: it keeps the name it has
                string keep = old != null ? S(old, "name") : fileName;
                string dest = Path.Combine(dir, keep);
                CopyOver(sourcePath, dest);
                SetWritable(dest, false);
                var entry = new Dictionary<string, object> { { "name", keep }, { "bytes", bytes }, { "sha1", Sha1File(dest) }, { "by", by ?? "" }, { "at", at }, { "note", (note ?? "").Trim() } };
                if (old != null) list[list.IndexOf(old)] = entry; else list.Add(entry);
                var next = new Dictionary<string, object>(record);
                next["attachments"] = list.ToArray();
                var notes = A(record, "notes");
                notes.Add(new Dictionary<string, object> { { "at", at }, { "by", by ?? "" }, { "text", (old != null ? "attachment replaced: " : "attached: ") + keep + ((note ?? "").Trim() == "" ? "" : "  (" + note.Trim() + ")") } });
                next["notes"] = notes.ToArray();
                WriteRecord(vault, next, at);
                return 0;
            });
        }

        /// <summary>Takes an added file off a document, under the same rule as adding. The file is deleted from the vault.</summary>
        public static void RemoveAttachment(VaultRef vault, string by, string name, string fileName, string at = null)
        {
            at = at ?? NowIso();
            Locked(vault, by, () =>
            {
                var record = MustHave(vault, name);
                RequireWrite(vault, by, record, "remove a file from");
                var list = A(record, "attachments");
                var old = list.Select(D).FirstOrDefault(d => d != null && string.Equals(S(d, "name"), fileName, StringComparison.OrdinalIgnoreCase));
                if (old == null) throw new VaultException("\"" + S(record, "name") + "\" has no attachment \"" + fileName + "\"");
                string path = Path.Combine(AttachDirOf(vault, record), S(old, "name"));
                if (File.Exists(path)) { SetWritable(path, true); File.Delete(path); }
                list.Remove(old);
                var next = new Dictionary<string, object>(record);
                if (list.Count > 0) next["attachments"] = list.ToArray(); else next.Remove("attachments");
                var notes = A(record, "notes");
                notes.Add(new Dictionary<string, object> { { "at", at }, { "by", by ?? "" }, { "text", "attachment removed: " + S(old, "name") } });
                next["notes"] = notes.ToArray();
                WriteRecord(vault, next, at);
                return 0;
            });
        }

        // ---------------- files put into a folder ----------------
        /// <summary>The document that has a file of that very name among its own files (the drawing PDF of a part, its
        /// STEP model...), or "".</summary>
        static string HolderOfFile(VaultRef vault, string fileName)
        {
            var record = ReadKey(vault, KeyOf(fileName));
            object files;
            if (record == null || !record.TryGetValue("files", out files) || D(files) == null) return "";
            return D(files).Values.Any(f => string.Equals(S(D(f), "name"), fileName, StringComparison.OrdinalIgnoreCase)) ? S(record, "name") : "";
        }

        /// <summary>Puts a file of any kind into a project of the vault ("" = outside every project). A new file
        /// needs the right to write in that project. A file of that name that is in the vault already is replaced by
        /// its owner only, as its next revision, and stays in the project it is in.</summary>
        /// <returns>added | updated | unchanged (the very same file is there already)</returns>
        public static string AddFile(VaultRef vault, string by, string project, string sourcePath, string note = "", string at = null)
        {
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) throw new VaultException("the file is not there: " + sourcePath);
            string fileName = Path.GetFileName(sourcePath);
            if (fileName.StartsWith(".") || DirOf(fileName) != fileName) throw new VaultException("\"" + fileName + "\" cannot be a file name in the vault");
            at = at ?? NowIso();
            return Locked(vault, by, () =>
            {
                string key = PlainKey(fileName);
                var old = ReadKey(vault, key);
                string name = fileName;
                if (old != null)
                {
                    if (S(D(old["item"]), "kind") != PlainKind) throw new VaultException("\"" + S(old, "name") + "\" is a document of the vault already; a file cannot take its name");
                    if (OwnerDict(old) == null)
                        throw new VaultException("\"" + S(old, "name") + "\" is in the vault already" + (S(old, "project") == "" ? "" : ", in the project \"" + S(old, "project") + "\"")
                            + "; take ownership of it to put a newer file in its place");
                    if (S(OwnerDict(old), "user") != by) throw OwnedBy(old);
                    name = S(old, "name");
                }
                else
                {
                    if (vault.Items.Values.Any(v => string.Equals(S(D(v), "dir"), DirOf(fileName), StringComparison.OrdinalIgnoreCase)))
                        throw new VaultException("\"" + fileName + "\" is a document of the vault already; a file cannot take its name");
                    string holder = HolderOfFile(vault, fileName);
                    if (holder != "") throw new VaultException("\"" + fileName + "\" is in the vault already, as a file of \"" + holder + "\"");
                    var access = AccessOf(vault, by, ExistingProject(vault, project));
                    if (!access.CanWrite) throw new VaultException(by + " may not put files into " + Where(ExistingProject(vault, project)) + ": " + access.Why);
                }
                var entry = new VaultEntry
                {
                    Name = name, Project = project,
                    Item = old != null ? D(old["item"]) : new Dictionary<string, object> { { "name", name }, { "kind", PlainKind } },
                    Files = new Dictionary<string, string> { { PlainKind, sourcePath } },
                };
                var report = CheckinLocked(vault, new[] { entry }, by ?? "", at, (note ?? "").Trim());
                if (report.Denied.Count > 0) throw new VaultException(by + " may not write to \"" + name + "\"");
                if (report.Missing.Count > 0) throw new VaultException("\"" + name + "\" was not put into the vault: " + string.Join("; ", report.Missing));
                return report.Added.Count > 0 ? "added" : report.Updated.Count > 0 ? "updated" : "unchanged";
            });
        }
    }
}
