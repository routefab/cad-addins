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
        // the year in the brackets is when that SolidWorks was built: a first service pack is built the year before its release
        Check("the release is read from the number, not from the build year", SwFileVersion.YearOf(new[] { "9000[2016/286]", "19000[2025/260]" }) == "2026" && SwFileVersion.YearOf(new[] { "9000[2015/301]" }) == "2016",
            SwFileVersion.YearOf(new[] { "9000[2016/286]", "19000[2025/260]" }) + " " + SwFileVersion.YearOf(new[] { "9000[2015/301]" }));
        Check("a number that is not understood: the year in the brackets is taken", SwFileVersion.YearOf(new[] { "4400[2011]" }) == "2011", SwFileVersion.YearOf(new[] { "4400[2011]" }));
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

            // which revision of a part comes to the working folder when an assembly that holds it is opened
            string insideWhy;
            Check("inside an assembly: the newest revision, when this SolidWorks can open it", SwFileVersion.InsideRevision(record, 0, "2026", null, out insideWhy) == 3 && insideWhy == "newest", insideWhy);
            Check("inside an assembly: the last revision an older SolidWorks can open", SwFileVersion.InsideRevision(record, 0, "2016", null, out insideWhy) == 1 && insideWhy == "release", insideWhy);
            Check("inside an assembly: the older revision that is open stays", SwFileVersion.InsideRevision(record, 1, "2026", null, out insideWhy) == 1 && insideWhy == "chosen", insideWhy);
            Check("inside an assembly: the open older revision stays also when the newest is of a newer SolidWorks", SwFileVersion.InsideRevision(record, 1, "2016", null, out insideWhy) == 1 && insideWhy == "chosen", insideWhy);
            Check("inside an assembly: a revision this SolidWorks cannot open gives way to the last one it can", SwFileVersion.InsideRevision(record, 2, "2016", null, out insideWhy) == 1 && insideWhy == "release", insideWhy);
            Check("inside an assembly: the newest revision is not an older one chosen", SwFileVersion.InsideRevision(record, 3, "2026", null, out insideWhy) == 3 && insideWhy == "newest", insideWhy);
            Check("inside an assembly: the running SolidWorks not known - the newest", SwFileVersion.InsideRevision(record, 0, "", null, out insideWhy) == 3 && insideWhy == "newest", insideWhy);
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

            // a release the vault was not told (a check-in that could not ask, an older add-in): the file itself is asked
            Func<int, string> newerFile = rev => "2026";
            Check("a release the vault was not told is asked from the file", SwFileVersion.YearAt(oldRecord, 1, newerFile) == "2026" && SwFileVersion.YearAt(oldRecord, 1, null) == "");
            Check("an older SolidWorks gets no revision of a file found to be newer", SwFileVersion.RevisionFor(oldRecord, "2016", newerFile) == 0 && SwFileVersion.RevisionFor(oldRecord, "2026", newerFile) == 1);
            Check("what the vault was told is not asked again", SwFileVersion.YearAt(heldRecord, 2, rev => "1999") == "2016", SwFileVersion.YearAt(heldRecord, 2, rev => "1999"));
            // the same document saved again in a newer SolidWorks, checked in without the release being told
            string workOld = Path.Combine(root, "work-old");
            Directory.CreateDirectory(workOld);
            Vault.TakeOwnership(vault, "1001-OLD", "tester", workOld);
            Vault.Checkout(vault, "1001-OLD", workOld, "tester", new[] { "cad" });
            string oldAgain = Path.Combine(workOld, "1001-OLD.SLDPRT");
            File.SetAttributes(oldAgain, FileAttributes.Normal); File.WriteAllText(oldAgain, "saved in the newer SolidWorks");
            Vault.CheckinWorkWithSent(vault, "1001-OLD", workOld, "tester", "", false, new Dictionary<string, string> { { "cad", oldAgain } });
            var oldTwice = Vault.ReadItem(vault, "1001-OLD");
            Func<int, string> byFile = rev => File.ReadAllText(Vault.FileAtRevision(vault, oldTwice, "cad", rev)).Contains("newer") ? "2026" : "2016";
            Check("not told at the check-in: the newest revision an older SolidWorks can open is found from the files", Vault.I(oldTwice, "rev") == 2 && SwFileVersion.EffectiveYear(oldTwice, 2) == ""
                && SwFileVersion.RevisionFor(oldTwice, "2016", byFile) == 1 && SwFileVersion.RevisionFor(oldTwice, "2026", byFile) == 2 && SwFileVersion.RevisionFor(oldTwice, "2016") == 2,
                Vault.I(oldTwice, "rev") + " " + SwFileVersion.RevisionFor(oldTwice, "2016", byFile));
            string whyOld;
            Check("inside an assembly, releases found from the files: the chosen older revision stays, not the last openable one by itself",
                SwFileVersion.InsideRevision(oldTwice, 1, "2016", byFile, out whyOld) == 1 && whyOld == "chosen" && SwFileVersion.InsideRevision(oldTwice, 0, "2016", byFile, out whyOld) == 1 && whyOld == "release", whyOld);

            // the list of the vault tells the release of every document's newest file - the tree shows it
            var listed = Vault.List(vault, work, "tester").Items;
            Check("the list row carries the release of the newest SolidWorks file", listed.First(i => i.Name == "1000-PLATE").CadYear == "2026" && listed.First(i => i.Name == "1003-HELD").CadYear == "2016" && listed.First(i => i.Name == "1001-OLD").CadYear == "",
                string.Join(",", listed.Select(i => i.Name + ":" + i.CadYear)));
            Check("what the tree says about a row", SwFileVersion.RowNote("2026", "2016") == "SolidWorks 2026 - newer than this SolidWorks" && SwFileVersion.RowNote("2016", "2026") == "" && SwFileVersion.RowNote("2026", "2026") == ""
                && SwFileVersion.RowNote("", "2016") == "" && SwFileVersion.RowNote("2026", "") == "", SwFileVersion.RowNote("2026", "2016"));

            // a check-in from another CAD writes that program's version with its revision: it says nothing about the SolidWorks file
            var other = entry("2707.1.23"); other.Name = "1003-HELD"; other.Item["name"] = "1003-HELD";
            string heldStep = Path.Combine(work2, "1003-HELD.step"); File.WriteAllText(heldStep, "step from another CAD");
            other.Files = new Dictionary<string, string> { { "step", heldStep } };
            Vault.Checkin(vault, new[] { other }, "tester", null, "from another CAD");
            var afterOther = Vault.ReadItem(vault, "1003-HELD");
            Check("the version of another CAD is not the release of the SolidWorks file", Vault.I(afterOther, "rev") == 3 && SwFileVersion.EffectiveYear(afterOther, 3) == "2016", Vault.I(afterOther, "rev") + " " + SwFileVersion.EffectiveYear(afterOther, 3));

            // going back with an older SolidWorks: the last revision it can open becomes the working copy of the owner;
            // checked in, it is the newest revision again, and the newer one stays in the history
            string work3 = Path.Combine(root, "work3");
            Directory.CreateDirectory(work3);
            string backPart = Path.Combine(work3, "1000-PLATE.SLDPRT");
            bool refused = false;
            try { Vault.TakeOlderRevision(vault, "1000-PLATE", 1, work3, "tester"); } catch (VaultException) { refused = true; }
            Check("going back needs the ownership first", refused && !File.Exists(backPart));
            Vault.TakeOwnership(vault, "1000-PLATE", "tester", work3);
            Vault.Checkout(vault, "1000-PLATE", work3, "tester", new[] { "cad" });
            Check("before going back the working copy is the newest file", File.ReadAllText(backPart) == "saved again in 2026");
            var back = Vault.TakeOlderRevision(vault, "1000-PLATE", 1, work3, "tester");
            Check("the 2016 revision replaces the untouched newest copy and is writable", back.Count == 1 && back[0].Kind == "cad" && back[0].State == "replaced" && back[0].Writable
                && File.ReadAllText(backPart) == "saved in 2016" && (File.GetAttributes(backPart) & FileAttributes.ReadOnly) == 0, back.Count + " " + (back.Count > 0 ? back[0].State : ""));
            Check("the working folder knows which revision the copy is of", Vault.WorkRevision(work3, "1000-PLATE.SLDPRT") == 1, Vault.WorkRevision(work3, "1000-PLATE.SLDPRT").ToString());
            Check("asked again - the copy is current", Vault.TakeOlderRevision(vault, "1000-PLATE", 1, work3, "tester")[0].State == "current");
            File.WriteAllText(backPart, "changed with 2016");
            Check("work done on it is kept when it is opened again", Vault.TakeOlderRevision(vault, "1000-PLATE", 1, work3, "tester")[0].State == "kept" && File.ReadAllText(backPart) == "changed with 2016");
            Check("an older file goes into the vault only from its owner", SwFileVersion.OlderFileGoesIn("2026", "2016", true) && !SwFileVersion.OlderFileGoesIn("2026", "2016", false)
                && SwFileVersion.OlderFileGoesIn("2016", "2016", false) && SwFileVersion.OlderFileGoesIn("2016", "2026", false) && SwFileVersion.OlderFileGoesIn("", "2016", false));
            Vault.CheckinWorkWithSent(vault, "1000-PLATE", work3, "tester", "back to 2016", false, new Dictionary<string, string> { { "cad", backPart } }, null, false, null, null, null, "2016");
            var returned = Vault.ReadItem(vault, "1000-PLATE");
            Check("checked in: the 2016 file is the newest revision again", Vault.I(returned, "rev") == 4 && SwFileVersion.EffectiveYear(returned, 4) == "2016" && SwFileVersion.RevisionFor(returned, "2016") == 4
                && File.ReadAllText(Vault.FilePath(vault, returned, "cad")) == "changed with 2016", Vault.I(returned, "rev") + " " + SwFileVersion.EffectiveYear(returned, 4));
            Check("the 2026 revision stays in the history with its file", SwFileVersion.EffectiveYear(returned, 3) == "2026" && File.ReadAllText(Vault.FileAtRevision(vault, returned, "cad", 3)) == "saved again in 2026");
            Check("the list row now says 2016", Vault.List(vault, work3, "tester").Items.First(i => i.Name == "1000-PLATE").CadYear == "2016");

            // a changed copy the vault does not know (work of the newer SolidWorks not checked in) is never overwritten
            string work4 = Path.Combine(root, "work4");
            Directory.CreateDirectory(work4);
            string unsaved = Path.Combine(work4, "1000-PLATE.SLDPRT");
            Vault.TakeOwnership(vault, "1000-PLATE", "tester", work4);
            Vault.Checkout(vault, "1000-PLATE", work4, "tester", new[] { "cad" });
            File.SetAttributes(unsaved, FileAttributes.Normal); File.WriteAllText(unsaved, "work of the newer SolidWorks, not checked in");
            string why = "";
            try { Vault.TakeOlderRevision(vault, "1000-PLATE", 1, work4, "tester"); } catch (VaultException ex) { why = ex.Message; }
            Check("a changed copy the vault does not have is not overwritten - said why", why.Contains("1000-PLATE.SLDPRT") && File.ReadAllText(unsaved) == "work of the newer SolidWorks, not checked in", why);

            // an older revision shown in the working folder itself: to look at, and so that an assembly opened there shows it
            var shownKept = Vault.ShowOlderRevision(vault, "1000-PLATE", 1, work4, "tester", new[] { "cad" });
            Check("shown in the working folder: a changed copy the vault does not have is left as it is", shownKept.Count == 1 && shownKept[0].State == "kept" && File.ReadAllText(unsaved) == "work of the newer SolidWorks, not checked in",
                shownKept.Count + " " + (shownKept.Count > 0 ? shownKept[0].State : ""));
            string work5 = Path.Combine(root, "work5");
            Directory.CreateDirectory(work5);
            string seen = Path.Combine(work5, "1000-PLATE.SLDPRT");
            Vault.Checkout(vault, "1000-PLATE", work5, "tester", new[] { "cad" });
            Check("the owner's copy of the newest file is writable", File.ReadAllText(seen) == "changed with 2016" && (File.GetAttributes(seen) & FileAttributes.ReadOnly) == 0);
            var shown = Vault.ShowOlderRevision(vault, "1000-PLATE", 3, work5, "tester", new[] { "cad" });
            Check("an untouched copy of the newest file is not work: the older revision takes its place, read-only", shown.Count == 1 && shown[0].State == "replaced" && !shown[0].Writable
                && File.ReadAllText(seen) == "saved again in 2026" && (File.GetAttributes(seen) & FileAttributes.ReadOnly) != 0, shown.Count + " " + (shown.Count > 0 ? shown[0].State : ""));
            Check("the working folder knows the revision: an old copy, not work", Vault.WorkRevision(work5, "1000-PLATE.SLDPRT") == 3 && Vault.WorkState(vault, "1000-PLATE", work5)["cad"] == "outdated",
                Vault.WorkRevision(work5, "1000-PLATE.SLDPRT") + " " + Vault.WorkState(vault, "1000-PLATE", work5)["cad"]);
            Check("asked again - the copy is current", Vault.ShowOlderRevision(vault, "1000-PLATE", 3, work5, "tester", new[] { "cad" })[0].State == "current");
            var shownFirst = Vault.ShowOlderRevision(vault, "1000-PLATE", 1, work5, "tester", new[] { "cad" });
            Check("another older revision takes the place of a read-only copy", shownFirst[0].State == "replaced" && File.ReadAllText(seen) == "saved in 2016" && Vault.WorkRevision(work5, "1000-PLATE.SLDPRT") == 1);
            // the newest comes back with the ordinary open; for its owner it is writable again
            var again = Vault.Checkout(vault, "1000-PLATE", work5, "tester", new[] { "cad" });
            Check("the ordinary open brings the newest file back", File.ReadAllText(seen) == "changed with 2016" && again[0].Writable && (File.GetAttributes(seen) & FileAttributes.ReadOnly) == 0, again[0].State);
            // going back from a copy shown that way: it is that revision already, it only becomes writable
            Vault.ShowOlderRevision(vault, "1000-PLATE", 3, work5, "tester", new[] { "cad" });
            var taken = Vault.TakeOlderRevision(vault, "1000-PLATE", 3, work5, "tester", new[] { "cad" });
            Check("going back from a shown older revision makes it writable", taken[0].State == "current" && (File.GetAttributes(seen) & FileAttributes.ReadOnly) == 0 && File.ReadAllText(seen) == "saved again in 2026", taken[0].State);
            Check("shown again while it is the owner's writable copy: left writable", Vault.ShowOlderRevision(vault, "1000-PLATE", 3, work5, "tester", new[] { "cad" })[0].Writable && (File.GetAttributes(seen) & FileAttributes.ReadOnly) == 0);

            // checked in the way the window does it (no file named): the older revision is the newest again
            Check("a revision gone back to is known as chosen on purpose", Vault.OlderCopyRevision(work5, "1000-PLATE.SLDPRT") == 3 && Vault.CopyStand(vault, "1000-PLATE", "cad", work5) == "older",
                Vault.OlderCopyRevision(work5, "1000-PLATE.SLDPRT") + " " + Vault.CopyStand(vault, "1000-PLATE", "cad", work5));
            var backIn = Vault.CheckinWorkWithSent(vault, "1000-PLATE", work5, "tester", "back to the third", false, null, null, false, null, null, null, "2026");
            var afterBack = Vault.ReadItem(vault, "1000-PLATE");
            Check("checked in unchanged: the older revision is the newest again, the ones after it stay", backIn.Value.Contains("cad") && Vault.I(afterBack, "rev") == 5
                && File.ReadAllText(Vault.FilePath(vault, afterBack, "cad")) == "saved again in 2026" && File.ReadAllText(Vault.FileAtRevision(vault, afterBack, "cad", 4)) == "changed with 2016",
                Vault.I(afterBack, "rev") + " " + string.Join(",", backIn.Value));
            Check("after the check-in the copy is the newest one: nothing is marked", Vault.OlderCopyRevision(work5, "1000-PLATE.SLDPRT") == 0 && Vault.CopyStand(vault, "1000-PLATE", "cad", work5) == "current",
                Vault.CopyStand(vault, "1000-PLATE", "cad", work5));

            // an older revision put there for an assembly (the person did not pick it) is only an old copy
            Vault.ShowOlderRevision(vault, "1000-PLATE", 1, work5, "tester", new[] { "cad" });
            Check("put there for an assembly: an old copy, not chosen", Vault.CopyStand(vault, "1000-PLATE", "cad", work5) == "stale" && Vault.OlderCopyRevision(work5, "1000-PLATE.SLDPRT") == 0,
                Vault.CopyStand(vault, "1000-PLATE", "cad", work5));
            Vault.TakeOwnership(vault, "1000-PLATE", "tester", work5);
            string staleSaid = "";
            try { Vault.CheckinWorkWithSent(vault, "1000-PLATE", work5, "tester"); } catch (VaultException ex) { staleSaid = ex.Message; }
            Check("an old copy nobody chose does not go in by itself", staleSaid.Contains("older revision") && Vault.I(Vault.ReadItem(vault, "1000-PLATE"), "rev") == 5, staleSaid);
            // picked by the person: it is the same file, now chosen - checked in, the first revision is the newest
            Vault.ShowOlderRevision(vault, "1000-PLATE", 1, work5, "tester", new[] { "cad" }, true);
            Check("picked by the person: chosen", Vault.CopyStand(vault, "1000-PLATE", "cad", work5) == "older" && Vault.OlderCopyRevision(work5, "1000-PLATE.SLDPRT") == 1);
            Vault.ShowOlderRevision(vault, "1000-PLATE", 1, work5, "tester", new[] { "cad" });
            Check("brought again for an assembly: what the person chose stays chosen", Vault.OlderCopyRevision(work5, "1000-PLATE.SLDPRT") == 1);
            Vault.CheckinWorkWithSent(vault, "1000-PLATE", work5, "tester", "back to the first", false, null, null, false, null, null, null, "2016");
            var atFirst = Vault.ReadItem(vault, "1000-PLATE");
            Check("the first revision checked in is the newest again", Vault.I(atFirst, "rev") == 6 && File.ReadAllText(Vault.FilePath(vault, atFirst, "cad")) == "saved in 2016" && SwFileVersion.EffectiveYear(atFirst, 6) == "2016",
                Vault.I(atFirst, "rev") + " " + SwFileVersion.EffectiveYear(atFirst, 6));

            // going back brings the flat pattern of that revision back with the CAD file
            string work6 = Path.Combine(root, "work6");
            Directory.CreateDirectory(work6);
            string expPart = Path.Combine(work, "1006-EXP.SLDPRT"), expDxf = Path.Combine(work, "1006-EXP.dxf");
            Func<VaultEntry> exp = () => new VaultEntry
            {
                Name = "1006-EXP", Item = new Dictionary<string, object> { { "kind", "other" }, { "name", "1006-EXP" } },
                Files = new Dictionary<string, string> { { "cad", expPart }, { "dxf", expDxf } },
            };
            File.WriteAllText(expPart, "part one"); File.WriteAllText(expDxf, "flat one");
            Vault.Checkin(vault, new[] { exp() }, "tester", null, "one");
            File.WriteAllText(expPart, "part two"); File.WriteAllText(expDxf, "flat two");
            Vault.Checkin(vault, new[] { exp() }, "tester", null, "two");
            Vault.Checkout(vault, "1006-EXP", work6, "tester", new[] { "cad", "dxf" });
            Vault.ShowOlderRevision(vault, "1006-EXP", 1, work6, "tester", new[] { "cad" }, true);
            Vault.TakeOwnership(vault, "1006-EXP", "tester", work6);
            Vault.CheckinWorkWithSent(vault, "1006-EXP", work6, "tester");
            var expNow = Vault.ReadItem(vault, "1006-EXP");
            Check("going back brings the flat pattern of that revision back too", Vault.I(expNow, "rev") == 3 && File.ReadAllText(Vault.FilePath(vault, expNow, "cad")) == "part one"
                && File.ReadAllText(Vault.FilePath(vault, expNow, "dxf")) == "flat one" && File.ReadAllText(Path.Combine(work6, "1006-EXP.dxf")) == "flat one",
                Vault.I(expNow, "rev") + " " + File.ReadAllText(Vault.FilePath(vault, expNow, "dxf")) + " / " + File.ReadAllText(Path.Combine(work6, "1006-EXP.dxf")));
            Check("...and the working folder shows nothing changed after it", !Vault.WorkState(vault, "1006-EXP", work6).ContainsValue("modified"), string.Join(",", Vault.WorkState(vault, "1006-EXP", work6).Select(kv => kv.Key + "=" + kv.Value)));
        }
        finally { try { foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(root, true); } catch { } }
        Console.WriteLine(_failed == 0 ? "ALL OK" : "FAILED " + _failed);
        return _failed == 0 ? 0 : 1;
    }
}
