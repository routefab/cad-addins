// "Send to RouteFab" and the vault: a send makes the newest files in the working folder - what it
// has exported (STEP, flat pattern DXF, drawing PDF) is written there under the names the vault uses. The vault itself
// is not touched: it gets a new revision only when the person checks in, and that check-in takes these files with the
// document. Nothing here can stop the sending: it is done first, and a failure with the folder is only said.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RouteFab.SolidWorks
{
    public partial class Exporter
    {
        /// <summary>Writes the exported files of this send into the working folder (Vault.PlaceExports).</summary>
        /// <param name="vaultDir">the vault folder of the settings ("" = no vault)</param>
        /// <param name="workDir">the working folder of the settings</param>
        /// <param name="files">document name (the file name without its extension) -> (step | dxf | pdf -> path)</param>
        /// <param name="assemblies">names of the assemblies among them</param>
        /// <param name="dump">the data of the send (its "components" say which are hidden, and where each one sits)</param>
        /// <param name="sigs">document name -> (kind -> the key the export is kept under in the add-in's cache; "" = none)</param>
        /// <param name="trustSigs">false when everything was exported again on purpose (Shift held)</param>
        /// <param name="sources">document name -> path of its SolidWorks file</param>
        /// <returns>a paragraph for the closing message; "" when no vault is set or there is nothing to say</returns>
        internal static string PutExportsIntoWork(string vaultDir, string workDir, Dictionary<string, Dictionary<string, string>> files, List<string> assemblies, object dump,
            Dictionary<string, Dictionary<string, string>> sigs = null, bool trustSigs = true, Dictionary<string, string> sources = null)
        {
            string dir = (vaultDir ?? "").Trim();
            if (dir == "" || files.Count == 0) return "";
            try
            {
                var incomplete = CompleteAssemblySteps(files, assemblies, dump);
                var done = Vault.PlaceExports(Vault.Open(dir), workDir, files, sigs, trustSigs, sources);
                incomplete = incomplete.Where(a => !done.Elsewhere.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
                string said = WorkSaid(done, incomplete, workDir);
                Log.Write("assembly send: working folder " + workDir + ": " + done.Placed.Count + " written" + (done.Placed.Count > 0 ? " (" + string.Join(", ", done.Placed) + ")" : "")
                    + ", " + done.Same + " the same, " + done.Kept.Count + " left (newer, not from a send)" + (done.Kept.Count > 0 ? " (" + string.Join(", ", done.Kept) + ")" : "")
                    + ", " + done.Failed.Count + " not written" + (done.Failed.Count > 0 ? " (" + string.Join(", ", done.Failed) + ")" : "")
                    + ", " + done.Elsewhere.Count + " document(s) not of the vault nor of this folder; the vault is not touched");
                return said;
            }
            catch (Exception ex)
            {
                Log.Write("assembly send: the exports were not put into the working folder: " + ex.Message);
                return "\n\nVault: the exported files could not be put into the working folder (" + ex.Message + "). The sending itself is done.";
            }
        }

        /// <summary>SolidWorks leaves hidden components out of the STEP of an assembly. With their places in the data
        /// of the send they are put back (StepComplete), and the completed copy - written to the temporary folder,
        /// never over the exported file - is what goes to the working folder. The same is done by
        /// pdm\checkin-solidworks.cmd (pdm/from-solidworks.mjs), to the very same file.</summary>
        /// <returns>the assemblies whose hidden components could not be put back: their STEP stays as SolidWorks wrote it</returns>
        static List<string> CompleteAssemblySteps(Dictionary<string, Dictionary<string, string>> files, List<string> assemblies, object dump)
        {
            var incomplete = new List<string>();
            var data = Json.Obj(dump);
            object comps;
            if (data == null || !data.TryGetValue("components", out comps)) return incomplete;
            var components = Json.Arr(comps);
            Func<object, bool> isHidden = c => { var d = Json.Obj(c); object h; return d != null && d.TryGetValue("hidden", out h) && h is bool && (bool)h; };
            if (!components.Any(isHidden)) return incomplete;
            object docObj;
            string rootStem = data.TryGetValue("document", out docObj) ? Path.GetFileNameWithoutExtension(Json.Str(Json.Obj(docObj), "path")) : "";
            var latin1 = Encoding.GetEncoding(28591);
            string outDir = Path.Combine(Path.GetTempPath(), "routefab_assembly", "vault");
            foreach (string a in assemblies)
            {
                Dictionary<string, string> f;
                string step;
                if (!files.TryGetValue(a, out f) || !f.TryGetValue("step", out step) || !File.Exists(step)) continue;
                try
                {
                    string root = "";
                    if (!string.Equals(a, rootStem, StringComparison.OrdinalIgnoreCase))
                    {
                        // the STEP of a sub-assembly: its components are those under one of its instances
                        var instance = components.Select(Json.Obj).FirstOrDefault(c => c != null && string.Equals(Path.GetFileName(Json.Str(c, "path")), a + ".sldasm", StringComparison.OrdinalIgnoreCase));
                        if (instance == null) continue;
                        root = Json.Str(instance, "name");
                    }
                    var done = StepComplete.FromComponents(File.ReadAllText(step, latin1), components, root);
                    if (done.Hidden == 0) continue;
                    Log.Write("assembly send: hidden components of " + a + ": " + done.Added + " of " + done.Hidden + " put back into its STEP"
                        + (done.Note != "" ? " - " + done.Note : done.Missing.Count > 0 ? " - not placed: " + string.Join(", ", done.Missing) : ""));
                    if (done.Note != "" || done.Missing.Count > 0) incomplete.Add(a);
                    if (done.Added == 0) continue;
                    Directory.CreateDirectory(outDir);
                    string completed = Path.Combine(outDir, Regex.Replace(a, "[<>:\"/\\|?*]", "_") + ".step");
                    File.WriteAllText(completed, done.Text, latin1);
                    f["step"] = completed;
                }
                catch (Exception ex)
                {
                    Log.Write("assembly send: the STEP of " + a + " could not be completed with its hidden components: " + ex.Message);
                    incomplete.Add(a);
                }
            }
            return incomplete;
        }

        static string Few(List<string> names) { return string.Join(", ", names.Take(4)) + (names.Count > 4 ? " and " + (names.Count - 4) + " more" : ""); }

        /// <summary>What the closing message of a send says about the working folder and the vault. "" when nothing
        /// was written and there is nothing to warn of (the product is not kept in the vault, or nothing has changed).</summary>
        internal static string WorkSaid(VaultPlaced done, List<string> incomplete, string workDir)
        {
            var lines = new List<string>();
            if (done.Placed.Count > 0)
                lines.Add(done.Placed.Count + " exported file" + (done.Placed.Count == 1 ? "" : "s") + " written into the working folder (" + workDir + "): " + Few(done.Placed)
                    + ". The vault is not changed: " + (done.Placed.Count == 1 ? "it goes" : "they go") + " in with your next check-in.");
            if (done.Kept.Count > 0) lines.Add("left as " + (done.Kept.Count == 1 ? "it is" : "they are") + " in the working folder, newer than the export and not written by a send: " + Few(done.Kept) + ".");
            if (done.Failed.Count > 0) lines.Add("could not be written into the working folder (open in another program?): " + Few(done.Failed) + ".");
            if (incomplete != null && incomplete.Count > 0 && (done.Placed.Count > 0 || done.Same > 0))
                lines.Add("the STEP of " + Few(incomplete) + " lacks hidden components: SolidWorks leaves them out of a STEP, and they could not all be put back (the log says why).");
            return lines.Count == 0 ? "" : "\n\nVault: " + string.Join("\nVault: ", lines);
        }
    }
}
