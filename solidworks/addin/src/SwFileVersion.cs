// Which SolidWorks release a file is saved in, as the vault shows it ("SolidWorks 2016").
//
// A file saved in a newer release cannot be opened in an older one, so the vault keeps the release with every revision:
// people see which revisions are still in the old format and which were saved again in the new one.
// Nothing here calls SolidWorks: the caller asks SolidWorks for the version history of the file and passes the answer.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RouteFab.SolidWorks
{
    public static class SwFileVersion
    {
        /// <summary>The release year of the last save, out of the version history SolidWorks gives for a file: one entry
        /// for every release the file was saved in, oldest first, written as "9000[2016/286]". The release is read
        /// from the number (9000 = 2016, one thousand more every year). The year in the brackets is when that
        /// SolidWorks was built - the first service pack of a release is built the year before - so it is taken only
        /// when the number is not understood. "" when nothing can be read.</summary>
        public static string YearOf(IEnumerable<string> history)
        {
            string last = history == null ? null : history.LastOrDefault(h => !string.IsNullOrWhiteSpace(h));
            if (last == null) return "";
            var number = Regex.Match(last, @"^\s*(\d{4,5})\b");
            int n;
            if (number.Success && int.TryParse(number.Groups[1].Value, out n) && n >= 5000 && n % 1000 == 0) return (2007 + n / 1000).ToString();
            var year = Regex.Match(last, @"\[\s*((?:19|20)\d\d)");
            return year.Success ? year.Groups[1].Value : "";
        }

        /// <summary>The release year of the running SolidWorks out of its revision number ("24.x" = 2016).</summary>
        public static string YearOfRunning(string revisionNumber)
        {
            var m = Regex.Match(revisionNumber ?? "", @"^\s*(\d+)\.");
            int major;
            return m.Success && int.TryParse(m.Groups[1].Value, out major) && major >= 16 ? (1992 + major).ToString() : "";
        }

        /// <summary>A release year as the vault keeps it ("2016"); "" for anything else. Older tools wrote the number of
        /// the running program ("24.5.0") in the same place: that is not the release a file is saved in.</summary>
        public static string Year(string value)
        {
            string v = (value ?? "").Trim();
            return Regex.IsMatch(v, @"^(?:19|20)\d\d$") ? v : "";
        }

        /// <summary>The text people read: "SolidWorks 2016", "Fusion 2.0.19"; without a version only the program.
        /// The number of a SolidWorks program ("24.5.0") is shown as its year.</summary>
        public static string Label(string cad, string version)
        {
            bool solidworks = string.Equals(cad, "solidworks", StringComparison.OrdinalIgnoreCase);
            string program = solidworks ? "SolidWorks"
                : string.Equals(cad, "fusion", StringComparison.OrdinalIgnoreCase) ? "Fusion" : (cad ?? "");
            string shown = version ?? "";
            if (solidworks && Year(shown) == "" && YearOfRunning(shown) != "") shown = YearOfRunning(shown);
            return (program + " " + shown).Trim();
        }

        /// <summary>The release a revision of a vault document is saved in ("SolidWorks 2016"); "" when the vault was
        /// not told (documents put in before the release was recorded).</summary>
        public static string OfRevision(Dictionary<string, object> record, int rev)
        {
            string year = EffectiveYear(record, rev);
            return year == "" ? "" : Label("solidworks", year);
        }

        /// <summary>The release year of the CAD file a document has at a revision. A revision that did not change the
        /// CAD file (only a flat pattern, a drawing PDF...) carries the year on; a revision that changed the CAD file
        /// without telling the release is not known ("") - nothing is guessed.</summary>
        public static string EffectiveYear(Dictionary<string, object> record, int rev)
        {
            return Vault.CadYearAt(record, rev);
        }

        /// <summary>A check-in of a file saved in an older release than the vault's newest file. From the owner it goes
        /// in: the person took the document to go back to the older release, and the newer revision stays in the
        /// history. From anybody else it does not: it is an old copy, and it would cover the newer file.</summary>
        public static bool OlderFileGoesIn(string vaultYear, string fileYear, bool mine)
        {
            return !IsNewer(vaultYear, fileYear) || mine;
        }

        /// <summary>What the tree of the vault says next to a document whose file is saved in a newer release than the
        /// SolidWorks running: which release that is. "" - nothing to say (the same or an older release, or not known).</summary>
        public static string RowNote(string docYear, string runningYear)
        {
            return IsNewer(docYear, runningYear) ? "SolidWorks " + docYear + " - newer than this SolidWorks" : "";
        }

        /// <summary>Is release <paramref name="year"/> newer than <paramref name="than"/>? A year that is not known is
        /// never newer and nothing is newer than it: an unknown file is not held back.</summary>
        public static bool IsNewer(string year, string than)
        {
            int a, b;
            return int.TryParse(year, out a) && int.TryParse(than, out b) && a > b;
        }

        /// <summary>The assemblies that hold a document and are still saved in an older release than the SolidWorks
        /// running now. Saving the document in the running release takes it away from them: an older SolidWorks cannot
        /// open it any more. Empty when the document is already in the running release (or its release is not known),
        /// or when no assembly of an older release uses it.</summary>
        /// <param name="users">the assemblies that hold the document: name and the release each is saved in</param>
        public static List<string> OlderUsers(string runningYear, string docYear, IEnumerable<KeyValuePair<string, string>> users)
        {
            var held = new List<string>();
            if (!IsNewer(runningYear, docYear) || users == null) return held;
            foreach (var u in users) if (IsNewer(runningYear, u.Value)) held.Add(u.Key);
            return held;
        }

        /// <summary>The newest revision of a document that a SolidWorks of release <paramref name="runningYear"/> can
        /// open: the newest one whose CAD file is not saved in a newer release. 0 = there is none (the document was
        /// first saved in a newer release).</summary>
        /// <param name="ask">for revisions the vault was not told the release of: finds it out from the file itself
        /// (see <see cref="YearAt"/>); null = nobody to ask, such a revision is not held back</param>
        public static int RevisionFor(Dictionary<string, object> record, string runningYear, Func<int, string> ask = null)
        {
            if (record == null) return 0;
            for (int rev = Vault.I(record, "rev"); rev >= 1; rev--)
                if (!IsNewer(YearAt(record, rev, ask), runningYear)) return rev;
            return 0;
        }

        /// <summary>Which revision of a document inside an assembly comes to the working folder when the assembly is
        /// opened. The older revision that is open in the CAD program stays; a document that is not open comes as
        /// the newest one - or, when the newest is saved in a newer SolidWorks, as the last revision this one can open.</summary>
        /// <param name="chosen">the older revision of the document that is open now (0 = it is not open)</param>
        /// <param name="why">chosen | newest | release (the last one for this SolidWorks; the answer 0 = there is none)</param>
        public static int InsideRevision(Dictionary<string, object> record, int chosen, string runningYear, Func<int, string> ask, out string why)
        {
            int newest = Vault.I(record, "rev");
            if (chosen > 0 && chosen < newest && !IsNewer(YearAt(record, chosen, ask), runningYear)) { why = "chosen"; return chosen; }
            if (!IsNewer(YearAt(record, newest, ask), runningYear)) { why = "newest"; return newest; }
            why = "release";
            return RevisionFor(record, runningYear, ask);
        }

        /// <summary>The release year of the CAD file a document has at a revision: what the vault recorded; when the
        /// vault was not told (a check-in that could not ask), what <paramref name="ask"/> finds out about the file
        /// of that revision. "" = not known.</summary>
        public static string YearAt(Dictionary<string, object> record, int rev, Func<int, string> ask)
        {
            string year = EffectiveYear(record, rev);
            if (year != "" || ask == null || record == null) return year;
            return Year(ask(rev));
        }
    }
}
