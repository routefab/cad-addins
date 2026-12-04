// Tests of the SolidWorks file version shown in the vault: reading the release year out of what SolidWorks answers
// about a file, and keeping that year with every revision of the document.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RouteFab.SolidWorks;

static class SwFileVersionTest
{
    static int _failed;
    static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _failed++;
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (ok || detail == "" ? "" : "  " + detail));
    }

    static int Main()
    {
        // what SolidWorks answers: one entry for every release the file was saved in, oldest first
        Check("the year of the last save is taken", SwFileVersion.YearOf(new[] { "7000[2014]", "9000[2016]" }) == "2016");
        Check("a file saved again in a newer release", SwFileVersion.YearOf(new[] { "9000[2016]", "19000[2026]" }) == "2026");
        Check("a number without a year is still understood", SwFileVersion.YearOf(new[] { "9000" }) == "2016", SwFileVersion.YearOf(new[] { "9000" }));
        Check("a number without a year, newest release", SwFileVersion.YearOf(new[] { "8000", (19 * 1000).ToString() }) == "2026");
        Check("nothing answered - nothing claimed", SwFileVersion.YearOf(null) == "" && SwFileVersion.YearOf(new string[0]) == "" && SwFileVersion.YearOf(new[] { "abc" }) == "");
        Check("the text people read", SwFileVersion.Label("solidworks", "2016") == "SolidWorks 2016" && SwFileVersion.Label("solidworks", "") == "SolidWorks" && SwFileVersion.Label("fusion", "2.0.19") == "Fusion 2.0.19" && SwFileVersion.Label("", "") == "");
        Check("the running release: 24.x is 2016, 34.x is 2026", SwFileVersion.YearOfRunning("24.5.0") == "2016" && SwFileVersion.YearOfRunning("34.0.1") == "2026" && SwFileVersion.YearOfRunning("") == "");

        // the vault keeps the year with every revision
        string root = Path.Combine(Path.GetTempPath(), "lc-swver-" + Guid.NewGuid().ToString("N"));
        string vaultDir = Path.Combine(root, "vault"), work = Path.Combine(root, "work");
        Directory.CreateDirectory(work);
        try
        {
            var vault = Vault.Open(vaultDir, true, "test");
            string part = Path.Combine(work, "1000-PLATE.SLDPRT"), dxf = Path.Combine(work, "1000-PLATE.dxf");
            File.WriteAllText(part, "saved in 2016");
            Func<string, VaultEntry> entry = year => new VaultEntry
            {
                Name = "1000-PLATE", Item = new Dictionary<string, object> { { "kind", "other" }, { "name", "1000-PLATE" } },
                Files = new Dictionary<string, string> { { "cad", part } }, CadVersion = year,
                Source = new Dictionary<string, object> { { "cad", "solidworks" }, { "cadVersion", year } },
            };
            Vault.Checkin(vault, new[] { entry("2016") }, "tester", null, "first");
            File.WriteAllText(part, "saved again in 2026");
            Vault.Checkin(vault, new[] { entry("2026") }, "tester", null, "converted");
            var third = entry("2026"); File.WriteAllText(dxf, "flat"); third.Files["dxf"] = dxf;
            Vault.Checkin(vault, new[] { third }, "tester", null, "flat pattern added");
            var record = Vault.ReadItem(vault,"1000-PLATE");
            var history = Vault.A(record, "history").Select(h => Vault.S(Vault.D(h), "cadVersion")).ToArray();
            Check("every revision says which release its SolidWorks file is saved in", string.Join(",", history) == "2016,2026,2026", string.Join(",", history));
            Check("the document itself says the release of its newest file", Vault.S(Vault.D(record["source"]), "cadVersion") == "2026");
            Check("the text of a revision", SwFileVersion.OfRevision(record, 1) == "SolidWorks 2016" && SwFileVersion.OfRevision(record, 3) == "SolidWorks 2026", SwFileVersion.OfRevision(record, 1) + " / " + SwFileVersion.OfRevision(record, 3));

            // which revision an older SolidWorks can open: the newest one that is not saved in a newer release
            Check("SolidWorks 2016 gets the last 2016 revision, SolidWorks 2026 the newest", SwFileVersion.RevisionFor(record, "2016") == 1 && SwFileVersion.RevisionFor(record, "2026") == 3, SwFileVersion.RevisionFor(record, "2016") + " / " + SwFileVersion.RevisionFor(record, "2026"));
            Check("a release between the two still gets the 2016 revision", SwFileVersion.RevisionFor(record, "2020") == 1);
            Check("older than every revision - there is none to open", SwFileVersion.RevisionFor(record, "2015") == 0);
            Check("the running release not known - the newest revision, as before", SwFileVersion.RevisionFor(record, "") == 3);
            Check("newer / not newer", SwFileVersion.IsNewer("2026", "2016") && !SwFileVersion.IsNewer("2016", "2026") && !SwFileVersion.IsNewer("2016", "2016") && !SwFileVersion.IsNewer("", "2016") && !SwFileVersion.IsNewer("2026", ""));

            // a part shared by two assemblies: saving it in the newer release takes it away from the assembly still in the older one
            var users = new[] { new KeyValuePair<string, string>("2000-ASM-OLD", "2016"), new KeyValuePair<string, string>("2001-ASM-NEW", "2026"), new KeyValuePair<string, string>("2002-ASM-UNKNOWN", "") };
            Check("a 2016 part taken with SolidWorks 2026: the 2016 assembly that holds it is named", string.Join(",", SwFileVersion.OlderUsers("2026", "2016", users)) == "2000-ASM-OLD", string.Join(",", SwFileVersion.OlderUsers("2026", "2016", users)));
            Check("the part is already in the running release - nothing to warn about", SwFileVersion.OlderUsers("2026", "2026", users).Count == 0);
            Check("taken with the same SolidWorks as its files - nothing to warn about", SwFileVersion.OlderUsers("2016", "2016", users).Count == 0);
            Check("nobody else uses it - nothing to warn about", SwFileVersion.OlderUsers("2026", "2016", new KeyValuePair<string, string>[0]).Count == 0);

            // a revision that brought only a flat pattern keeps the release of the SolidWorks file it still has
            var flat = entry("2016"); flat.Name = "1002-FLAT"; flat.Item["name"] = "1002-FLAT";
            string flatPart = Path.Combine(work, "1002-FLAT.SLDPRT"), flatDxf = Path.Combine(work, "1002-FLAT.dxf");
            File.WriteAllText(flatPart, "p"); flat.Files["cad"] = flatPart;
            Vault.Checkin(vault, new[] { flat }, "tester", null, "first");
            var onlyDxf = entry(""); onlyDxf.Name = "1002-FLAT"; onlyDxf.Item["name"] = "1002-FLAT"; onlyDxf.Source = null;
            File.WriteAllText(flatDxf, "d"); onlyDxf.Files["cad"] = flatPart; onlyDxf.Files["dxf"] = flatDxf;
            Vault.Checkin(vault, new[] { onlyDxf }, "tester", null, "flat pattern, release not told");
            var flatRecord = Vault.ReadItem(vault, "1002-FLAT");
            Check("only the flat pattern changed: the release of the SolidWorks file is carried on", SwFileVersion.EffectiveYear(flatRecord, 2) == "2016", SwFileVersion.EffectiveYear(flatRecord, 2));
            File.WriteAllText(flatPart, "p changed");
            Vault.Checkin(vault, new[] { onlyDxf }, "tester", null, "the SolidWorks file changed, release not told");
            flatRecord = Vault.ReadItem(vault, "1002-FLAT");
            Check("the SolidWorks file changed and nobody said the release: not known, not guessed", SwFileVersion.EffectiveYear(flatRecord, 3) == "" && SwFileVersion.EffectiveYear(flatRecord, 2) == "2016");
            Check("the file at the revision an older SolidWorks gets is the old file", File.ReadAllText(Vault.FileAtRevision(vault, record, "cad", SwFileVersion.RevisionFor(record, "2016"))) == "saved in 2016");

            // the older revision comes into a folder of its own, read-only; the working folder is not used
            string apart = Path.Combine(work, "SolidWorks 2016");
            var copy = Vault.CopyAtRevision(vault, "1000-PLATE", 1, apart, "tester", new[] { "cad", "drw" });
            string copied = Path.Combine(apart, "1000-PLATE.SLDPRT");
            Check("the 2016 revision is copied into its own folder, read-only", copy.Count == 1 && copy[0].Path == copied && copy[0].State == "copied" && !copy[0].Writable
                && File.ReadAllText(copied) == "saved in 2016" && (File.GetAttributes(copied) & FileAttributes.ReadOnly) != 0, copy.Count + " " + (copy.Count > 0 ? copy[0].State : ""));
            Check("the working copy of the newest file is not touched", File.ReadAllText(part) == "saved again in 2026");
            Check("asked again - the copy is current", Vault.CopyAtRevision(vault, "1000-PLATE", 1, apart, "tester", new[] { "cad" })[0].State == "current");
            File.SetAttributes(copied, FileAttributes.Normal); File.WriteAllText(copied, "somebody works on it");
            Check("a copy made writable and changed is left as it is", Vault.CopyAtRevision(vault, "1000-PLATE", 1, apart, "tester", new[] { "cad" })[0].State == "kept" && File.ReadAllText(copied) == "somebody works on it");
            Check("the vault's own files stay as they were", Vault.S(Vault.D(Vault.ReadItem(vault, "1000-PLATE")["source"]), "cadVersion") == "2026" && Vault.I(Vault.ReadItem(vault, "1000-PLATE"), "rev") == 3);

            // older tools wrote the number of the running program ("24.5.0") where the release year of the file is kept
            Check("only a year counts as the release of a file", SwFileVersion.Year("2016") == "2016" && SwFileVersion.Year("24.5.0") == "" && SwFileVersion.Year("") == "" && SwFileVersion.Year(null) == "");
            Check("the number of the program is shown as its year", SwFileVersion.Label("solidworks", "24.5.0") == "SolidWorks 2016", SwFileVersion.Label("solidworks", "24.5.0"));

            // a document the vault already holds, checked in from the working folder: the release goes in with the new revision
            string work2 = Path.Combine(root, "work2");
            Directory.CreateDirectory(work2);
            var held = entry(""); held.Name = "1003-HELD"; held.Item["name"] = "1003-HELD";
            held.Source = new Dictionary<string, object> { { "cad", "solidworks" }, { "cadVersion", "24.5.0" }, { "config", "Default" } };
            string heldPart = Path.Combine(work2, "1003-HELD.SLDPRT"), heldDxf = Path.Combine(work2, "1003-HELD.dxf");
            File.WriteAllText(heldPart, "h"); held.Files["cad"] = heldPart;
            Vault.Checkin(vault, new[] { held }, "tester", null, "put in by an older tool");
            Vault.TakeOwnership(vault, "1003-HELD", "tester", work2);
            File.WriteAllText(heldDxf, "flat of h");
            Vault.CheckinWorkWithSent(vault, "1003-HELD", work2, "tester", "", false, new Dictionary<string, string> { { "cad", heldPart }, { "dxf", heldDxf } }, null, false, null, null, null, "2016");
            var heldRecord = Vault.ReadItem(vault, "1003-HELD");
            var heldHistory = Vault.A(heldRecord, "history");
            Check("checked in from the working folder: the new revision says the release", heldHistory.Count == 2 && Vault.S(Vault.D(heldHistory[1]), "cadVersion") == "2016" && SwFileVersion.OfRevision(heldRecord, 2) == "SolidWorks 2016",
                heldHistory.Count + " " + SwFileVersion.OfRevision(heldRecord, 2));
            Check("the document says it too and keeps what else it knew", Vault.S(Vault.D(heldRecord["source"]), "cadVersion") == "2016" && Vault.S(Vault.D(heldRecord["source"]), "config") == "Default",
                Vault.S(Vault.D(heldRecord["source"]), "cadVersion"));

            // a document put into the vault before the release was recorded: nothing is claimed for it
            var old = entry(""); old.Name = "1001-OLD"; old.Item["name"] = "1001-OLD"; old.Source.Remove("cadVersion");
            string oldPart = Path.Combine(work, "1001-OLD.SLDPRT"); File.WriteAllText(oldPart, "x"); old.Files["cad"] = oldPart;
            Vault.Checkin(vault, new[] { old }, "tester", null, "old way");
            var oldRecord = Vault.ReadItem(vault,"1001-OLD");
            Check("no release known - the revision says nothing", !Vault.D(Vault.A(oldRecord, "history")[0]).ContainsKey("cadVersion") && SwFileVersion.OfRevision(oldRecord, 1) == "");
            Check("no release known - any SolidWorks may try to open it", SwFileVersion.RevisionFor(oldRecord, "2016") == 1);
        }
        finally { try { foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(root, true); } catch { } }
        Console.WriteLine(_failed == 0 ? "ALL OK" : "FAILED " + _failed);
        return _failed == 0 ? 0 : 1;
    }
}
