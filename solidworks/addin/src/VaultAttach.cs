// Files added to a vault document: a calculation, a specification, a project PDF, a letter, a text file - any file
// that belongs with the part or assembly but is not made from its model. They lie in the document's own folder in the
// vault (items/<document>/attachments/<file name>) and are listed in its record:
//
//   item.json    "attachments": [ { "name", "bytes", "sha1", "by", "at", "note" } ]
//
// An added file belongs to the document's place in the vault, not to its model: adding or removing one leaves the
// revision and the owner as they are and writes a note (who, when, what). The document is not taken for it - anyone
// who may write in the document's project adds and removes files, also while another person owns the document. A
// file added under a name that is already there takes its place. The tools that do not know about added files keep
// the list untouched when they write the record.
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
    }
}
