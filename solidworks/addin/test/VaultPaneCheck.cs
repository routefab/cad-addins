// Looks at the vault window of the SolidWorks task pane without SolidWorks and without showing anything: the real
// VaultPane is built against a vault folder, a document is picked, and the window is painted into a PNG file. The
// right-click menu of that document is printed as text (what is offered, what is greyed out).
//
//   vault-pane-check.exe <vault folder> <output folder> <start of a document name to pick>
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using RouteFab.SolidWorks;

static class VaultPaneCheck
{
    static IEnumerable<Control> All(Control c) { foreach (Control x in c.Controls) { yield return x; foreach (var d in All(x)) yield return d; } }
    static IEnumerable<TreeNode> Nodes(TreeNodeCollection nodes) { foreach (TreeNode n in nodes) { yield return n; foreach (var d in Nodes(n.Nodes)) yield return d; } }

    [STAThread]
    static int Main(string[] args)
    {
        string vaultDir = args[0], outDir = args[1], pick = args.Length > 2 ? args[2] : "";
        Directory.CreateDirectory(outDir);
        Application.EnableVisualStyles();
        VaultPane.CheckVaultDir = vaultDir;
        VaultPane.CheckWorkDir = Path.Combine(outDir, "work");
        // The vault is a fresh copy on every run, so the working folder must be fresh too: what an earlier run into the
        // same output folder left there (copies, and what the folder remembers of them) belongs to another vault copy.
        if (Directory.Exists(VaultPane.CheckWorkDir))
        {
            foreach (var f in Directory.GetFiles(VaultPane.CheckWorkDir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(VaultPane.CheckWorkDir, true);
        }
        using (var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ClientSize = new Size(400, 860), FormBorderStyle = FormBorderStyle.None })
        using (var pane = new VaultPane(null, null) { Dock = DockStyle.Fill })
        {
            host.Controls.Add(pane);
            host.Show();   // far outside the screen: a window paints its inside only while it is shown
            Application.DoEvents();
            var tree = All(pane).OfType<TreeView>().First();
            tree.ExpandAll();
            var node = Nodes(tree.Nodes).FirstOrDefault(n => pick != "" && n.Text.StartsWith(pick, StringComparison.OrdinalIgnoreCase));
            Console.WriteLine("tree: " + Nodes(tree.Nodes).Count() + " rows; picked: " + (node == null ? "(nothing)" : node.Text));
            foreach (TreeNode top in tree.Nodes) foreach (TreeNode n in top.Nodes) Console.WriteLine("   " + n.Text + "  [" + n.Nodes.Count + "]");
            if (node != null) tree.SelectedNode = node;
            Application.DoEvents();
            using (var b = new Bitmap(host.Width, host.Height))
            {
                host.DrawToBitmap(b, new Rectangle(0, 0, host.Width, host.Height));
                b.Save(Path.Combine(outDir, "pane.png"), ImageFormat.Png);
            }
            typeof(VaultPane).GetMethod("FillMenu", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(pane, null);
            var menu = (ContextMenuStrip)typeof(VaultPane).GetField("_menu", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane);
            Console.WriteLine("menu: " + string.Join(" | ", menu.Items.Cast<ToolStripItem>().Select(i => i is ToolStripSeparator ? "--" : i.Text + (i.Enabled ? "" : " (off)"))));
            var say = (Label)typeof(VaultPane).GetField("_say", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane);
            Console.WriteLine("says: " + say.Text);

            // Projects made in the window and documents dragged onto them: what the mouse would do, done without the mouse.
            Func<string> menuNow = () =>
            {
                typeof(VaultPane).GetMethod("FillMenu", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(pane, null);
                return string.Join(" | ", menu.Items.Cast<ToolStripItem>().Select(i => i is ToolStripSeparator ? "--" : i.Text + (i.Enabled ? "" : " (off)")));
            };
            Func<string, TreeNode> byTag = tag => Nodes(tree.Nodes).FirstOrDefault(n => (n.Tag as string) == tag);
            Func<Func<string>, string> attempt = act => { try { return act() ?? "(nothing to do)"; } catch (VaultException ex) { return "REFUSED: " + ex.Message; } };
            tree.SelectedNode = tree.Nodes[0];
            Console.WriteLine("menu on the vault: " + menuNow());
            Console.WriteLine("new project: " + attempt(() => pane.MakeProject("", "Bandymas")));
            pane.Reload("");
            Console.WriteLine("picked after making: " + (tree.SelectedNode == null ? "(nothing)" : tree.SelectedNode.Text));
            Console.WriteLine("menu on a project: " + menuNow());
            Console.WriteLine("new project inside: " + attempt(() => pane.MakeProject("Bandymas", "Vidinis")));
            pane.Reload("");
            tree.ExpandAll();
            var doc = Nodes(tree.Nodes).FirstOrDefault(n => VaultPane.CanDrag(n) && ((string)n.Tag).StartsWith("d:"));
            var inner = Nodes(tree.Nodes).FirstOrDefault(n => (n.Tag as string ?? "").StartsWith("d:") && !VaultPane.CanDrag(n));
            Console.WriteLine("can be dragged: " + (doc == null ? "(no document)" : doc.Text) + "; cannot (it sits inside an assembly): " + (inner == null ? "(none)" : inner.Text));
            if (doc != null)
            {
                string tag = (string)doc.Tag, from = VaultPane.DropProject(doc);
                Console.WriteLine("dropped on Bandymas/Vidinis: " + attempt(() => pane.Dropped(tag, VaultPane.DropProject(byTag("p:Bandymas/Vidinis")), false)));
                pane.Reload("");
                tree.ExpandAll();
                var now = byTag(tag);
                Console.WriteLine("it was in \"" + from + "\", now in \"" + (now == null ? "?" : VaultPane.DropProject(now)) + "\"");
                Console.WriteLine("dropped where it already is: " + attempt(() => pane.Dropped(tag, "Bandymas/Vidinis", false)));
            }
            Console.WriteLine("project into itself: " + attempt(() => pane.Dropped("p:Bandymas", "Bandymas/Vidinis", false)));
            Console.WriteLine("project moved: " + attempt(() => pane.Dropped("p:Bandymas/Vidinis", "", false)));
            pane.Reload("");
            tree.ExpandAll();
            Console.WriteLine("top rows now: " + string.Join(" | ", tree.Nodes[0].Nodes.Cast<TreeNode>().Select(n => n.Text + " [" + n.Nodes.Count + "]")));
            var drawing = Nodes(tree.Nodes).FirstOrDefault(n => (n.Tag as string ?? "").StartsWith("w:"));
            Console.WriteLine("drawing row: " + (drawing == null ? "(none in this vault)" : drawing.Text + "   under   " + drawing.Parent.Text));
            if (drawing != null)
            {
                tree.SelectedNode = drawing;
                Console.WriteLine("menu on a drawing: " + menuNow());
            }
            Application.DoEvents();
            using (var b = new Bitmap(host.Width, host.Height))
            {
                host.DrawToBitmap(b, new Rectangle(0, 0, host.Width, host.Height));
                b.Save(Path.Combine(outDir, "pane-projects.png"), ImageFormat.Png);
            }

            // Several documents at once: Ctrl + click, Shift + click, the menu for them, one move for all.
            pane.Reload("");
            tree.ExpandAll();
            var homes = Nodes(tree.Nodes).Where(n => VaultPane.CanDrag(n) && ((string)n.Tag).StartsWith("d:")).ToList();
            if (homes.Count >= 4)
            {
                tree.SelectedNode = homes[0];
                pane.ClickWith(homes[2], true, false, new List<TreeNode> { homes[0] });
                pane.ClickWith(homes[3], true, false, pane.PickedNodes());
                Console.WriteLine("ctrl+click twice: " + pane.Picked().Count + " picked");
                pane.ClickWith(homes[2], true, false, pane.PickedNodes());
                Console.WriteLine("ctrl+click on a picked one: " + pane.Picked().Count + " picked");
                tree.SelectedNode = homes[0];
                Console.WriteLine("a plain pick: " + pane.Picked().Count + " picked");
                pane.ClickWith(homes[3], false, true, pane.PickedNodes());
                var several = pane.Picked();
                Console.WriteLine("shift+click: " + several.Count + " picked, from " + several.First().Name + " to " + several.Last().Name);
                Console.WriteLine("menu on several: " + menuNow());
                var facts = (Label)typeof(VaultPane).GetField("_facts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane);
                Console.WriteLine("facts for several: " + facts.Text.Replace("\n", " / "));
                Console.WriteLine("dragging one of them carries: " + pane.DragTags(homes[0]).Count + " documents");
                Application.DoEvents();
                using (var b = new Bitmap(host.Width, host.Height))
                {
                    host.DrawToBitmap(b, new Rectangle(0, 0, host.Width, host.Height));
                    b.Save(Path.Combine(outDir, "pane-several.png"), ImageFormat.Png);
                }
                var names = several.Select(s => s.Name).ToList();
                Console.WriteLine("moved together: " + attempt(() => pane.MoveDocuments(several, "Bandymas")));
                pane.Reload("");
                tree.ExpandAll();
                Console.WriteLine("in Bandymas now: " + pane.Picked().Count + " picked after the move; " + names.Count(nm => { var n = byTag("d:" + Vault.KeyOf(nm)); return n != null && VaultPane.DropProject(n) == "Bandymas"; }) + " of " + names.Count + " are there");
                pane.PickDocuments(names);
                Console.WriteLine("moved again: " + attempt(() => pane.MoveDocuments(pane.Picked(), "Bandymas")));

                // What is picked in SolidWorks is picked here: the names SolidWorks would give.
                Console.WriteLine("vault name of a library part: " + VaultPane.VaultNameOf(@"\\pc\SolidWorks Data (4)\browser\din\bolts and screws\socket head cap screw_din.sldprt", "DIN 912 M6 x 12 --- 12N") + "; of a part: " + VaultPane.VaultNameOf(@"C:\work\1000-COVER-P1.SLDPRT", "Default"));
                tree.CollapseAll();
                Console.WriteLine("picked from SolidWorks, one: " + pane.PickDocuments(new[] { names[1] }) + " found; the tree shows: " + (tree.SelectedNode == null ? "(nothing)" : tree.SelectedNode.Text) + "; under: " + (tree.SelectedNode == null || tree.SelectedNode.Parent == null ? "?" : tree.SelectedNode.Parent.Tag) + "; visible: " + (tree.SelectedNode != null && tree.SelectedNode.IsVisible));
                Console.WriteLine("picked from SolidWorks, three (one unknown to the vault): " + pane.PickDocuments(new[] { names[0], "no such document", names[2] }) + " found; " + pane.Picked().Count + " picked");
            }

            // A library part has no SolidWorks file in the vault: its picture is the one saved beside its revisions.
            var vault = Vault.Open(vaultDir);
            var bare = Vault.List(vault, VaultPane.CheckWorkDir, Environment.UserName).Items.FirstOrDefault(i => i.CadFile == "" && i.DrwFile == "" && i.Files.Contains("step"));
            if (bare != null)
            {
                var picture = (PictureBox)typeof(VaultPane).GetField("_picture", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane);
                var factsNow = (Label)typeof(VaultPane).GetField("_facts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane);
                pane.PickDocuments(new[] { bare.Name });
                Console.WriteLine("library part " + bare.Name + ": picture " + (picture.Image != null ? "shown" : "none") + "; facts: " + factsNow.Text.Replace("\n", " / "));
                File.Copy(Path.Combine(outDir, "pane.png"), Vault.PreviewPath(vault, bare.Name), true);
                tree.SelectedNode = tree.Nodes[0];
                pane.PickDocuments(new[] { bare.Name });
                Console.WriteLine("with a saved picture: " + (picture.Image != null ? "shown" : "none") + "; facts: " + factsNow.Text.Replace("\n", " / "));
            }

            // "Document Information": every tab painted, and what "Output To File" would write.
            pane.Reload("");
            foreach (string start in new[] { pick, bare == null ? "" : bare.Name }.Where(s => s != "").Distinct())
            {
                var row = Vault.List(vault, VaultPane.CheckWorkDir, Environment.UserName).Items.FirstOrDefault(i => i.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase));
                if (row == null || pane.PickDocuments(new[] { row.Name }) == 0) continue;
                using (var info = pane.MakeInfo())
                {
                    info.StartPosition = FormStartPosition.Manual;
                    info.Location = new Point(-32000, -32000);
                    info.ShowInTaskbar = false;
                    info.Show();
                    Application.DoEvents();
                    Console.WriteLine("information of " + row.Name + ": " + string.Join(", ", info.TabRows().Select(t => t.Key + " " + t.Value)));
                    string tag = start == pick ? "asm" : "lib";
                    for (int i = 0; i < info.Tabs.TabPages.Count; i++)
                    {
                        info.Tabs.SelectedIndex = i;
                        Application.DoEvents();
                        using (var b = new Bitmap(info.Width, info.Height))
                        {
                            info.DrawToBitmap(b, new Rectangle(0, 0, info.Width, info.Height));
                            b.Save(Path.Combine(outDir, "info-" + tag + "-" + (i + 1) + ".png"), ImageFormat.Png);
                        }
                    }
                    info.Tabs.SelectedIndex = start == pick ? 3 : 4;
                    Console.WriteLine("output to file (" + info.Tabs.SelectedTab.Text + "):\n" + string.Join("\n", info.TabText().Split('\n').Take(5).Select(l => "   | " + l.TrimEnd('\r'))));
                    info.Hide();
                }
            }
            // a drawing made later: the window that asks which document it belongs to, and what the check-in does
            pane.Reload("");
            {
                var rowsNow = Vault.List(vault, VaultPane.CheckWorkDir, Environment.UserName).Items;
                var withDrawing = rowsNow.FirstOrDefault(i => i.DrwFile != "" && i.CadFile != "");
                Console.WriteLine("open copies that follow the ownership: " + (withDrawing == null ? "(no drawing in this vault)" : string.Join(", ", VaultPane.CopyPaths(null, withDrawing).Select(p => Path.GetExtension(p).ToUpperInvariant()))));
                var target = rowsNow.FirstOrDefault(i => i.DrwFile == "" && i.CadFile != "" && i.Owner == "" && i.Access == "write" && i.Kind != "assembly");
                if (target == null) Console.WriteLine("drawing window: (no free part without a drawing in this vault)");
                else
                {
                    string made = Path.Combine(outDir, "a new drawing.SLDDRW");
                    File.WriteAllText(made, "a drawing made after the part was checked in");
                    using (var dlg = pane.MakeDrawingDialog(made, target.Name))
                    {
                        dlg.StartPosition = FormStartPosition.Manual;
                        dlg.Location = new Point(-32000, -32000);
                        dlg.ShowInTaskbar = false;
                        dlg.Show();
                        Application.DoEvents();
                        Console.WriteLine("drawing window: " + dlg.RowCount + " of " + rowsNow.Count + " documents; offered: " + (dlg.PickedName == target.Name ? "the model it shows" : "'" + dlg.PickedName + "'") + "; keeps ownership: " + dlg.Keep + "; hint: " + dlg.Hint);
                        using (var b = new Bitmap(dlg.Width, dlg.Height))
                        {
                            dlg.DrawToBitmap(b, new Rectangle(0, 0, dlg.Width, dlg.Height));
                            b.Save(Path.Combine(outDir, "drawing-dialog.png"), ImageFormat.Png);
                        }
                        dlg.Filter(target.Name.Substring(0, 5));
                        Console.WriteLine("found by the start of its name: " + (dlg.RowCount > 0 && dlg.RowCount < rowsNow.Count ? "fewer rows" : dlg.RowCount + " rows") + "; still picked: " + (dlg.PickedName == target.Name));
                        dlg.Filter("no document is called this");
                        Console.WriteLine("nothing found: " + dlg.RowCount + " rows; can be checked in: " + (dlg.PickedName != ""));
                        dlg.Hide();
                    }
                    using (var dlg = pane.MakeDrawingDialog(made, "a model the vault does not hold"))
                        Console.WriteLine("model not in the vault: offered: " + (dlg.PickedName == "" ? "(nothing)" : dlg.PickedName) + "; hint: " + dlg.Hint);
                    var theirs = rowsNow.FirstOrDefault(i => i.Access != "write" || (i.Owner != "" && !i.Mine));
                    if (theirs != null) using (var dlg = pane.MakeDrawingDialog(made, theirs.Name)) Console.WriteLine("a document that is not yours to change: can be checked in: " + (dlg.PickedName != ""));
                    Console.WriteLine("drawing checked in: " + attempt(() => pane.AttachDrawingTo(made, target.Name, "drawing added", false)).Replace(target.Name, "<part>"));
                    pane.Reload("");
                    tree.ExpandAll();
                    var home = byTag("d:" + Vault.KeyOf(target.Name));
                    var under = home == null ? null : home.Nodes.Cast<TreeNode>().FirstOrDefault(n => (n.Tag as string ?? "").StartsWith("w:"));
                    Console.WriteLine("in the tree afterwards: " + (under == null ? "(no drawing row)" : "drawing row " + (under.Text.StartsWith(target.Name + ".SLDDRW ") ? "named after the part" : under.Text)) + "; the file it came from is still there: " + File.Exists(made));
                    Console.WriteLine("the same drawing again: " + attempt(() => pane.AttachDrawingTo(made, target.Name, "", false)).Replace(target.Name, "<part>"));
                }
            }
            // "Open" asks before it touches files of the working folder that are newer than the vault's
            pane.Reload("");
            {
                string work = VaultPane.CheckWorkDir, me = Environment.UserName;
                var rowsNow = Vault.List(vault, work, me).Items;
                var asm = rowsNow.FirstOrDefault(i => i.CadFile != "" && i.Kind == "assembly" && rowsNow.Any(p => p.CadFile != "" && p.Owner == "" && i.Children.Any(c => c.Key == p.Key)));
                if (asm == null) Console.WriteLine("newer window: (no assembly with a free part in this vault)");
                else
                {
                    var part = rowsNow.First(p => p.CadFile != "" && p.Owner == "" && asm.Children.Any(c => c.Key == p.Key));
                    // the part is opened from the vault, the assembly file is not in the working folder yet
                    string partCopy = Vault.Checkout(vault, part.Name, work, me, new[] { "cad" })[0].Path;
                    string asmCopy = Path.Combine(work, asm.CadFile);
                    if (File.Exists(asmCopy)) { File.SetAttributes(asmCopy, FileAttributes.Normal); File.Delete(asmCopy); }
                    using (var none = pane.MakeNewerDialog(vault, work, part)) Console.WriteLine("a copy just opened from the vault: " + (none == null ? "no question" : none.RowCount + " files asked about"));
                    // then the part is changed without ownership, and an assembly file of that name is saved there by hand
                    File.SetAttributes(partCopy, FileAttributes.Normal);
                    File.WriteAllText(partCopy, "changed without ownership");
                    File.SetLastWriteTimeUtc(partCopy, DateTime.UtcNow.AddHours(1));
                    File.WriteAllText(asmCopy, "saved here by hand");
                    File.SetLastWriteTimeUtc(asmCopy, DateTime.UtcNow.AddHours(2));
                    Func<string, string> plain = t => t.Replace(part.CadFile, "<part file>").Replace(asm.CadFile, "<assembly file>");
                    using (var dlg = pane.MakeNewerDialog(vault, work, asm))
                    {
                        if (dlg == null) Console.WriteLine("newer window: (not shown)");
                        else
                        {
                            dlg.StartPosition = FormStartPosition.Manual;
                            dlg.Location = new Point(-32000, -32000);
                            dlg.ShowInTaskbar = false;
                            dlg.Show();
                            Application.DoEvents();
                            Console.WriteLine("newer window: " + dlg.RowCount + " files; left as they are: " + dlg.Keep.Count + "; replaced: " + dlg.Replace.Count);
                            for (int i = 0; i < dlg.RowCount; i++) Console.WriteLine("   | " + plain(dlg.RowText(i)));
                            using (var b = new Bitmap(dlg.Width, dlg.Height))
                            {
                                dlg.DrawToBitmap(b, new Rectangle(0, 0, dlg.Width, dlg.Height));
                                b.Save(Path.Combine(outDir, "newer-dialog.png"), ImageFormat.Png);
                            }
                            Console.WriteLine("said when nothing is ticked:" + plain(VaultPane.NewerSaid(dlg.Keep, dlg.Replace)));
                            dlg.TickAll(true);
                            Console.WriteLine("all ticked: left as they are: " + dlg.Keep.Count + "; replaced: " + dlg.Replace.Count);
                            Console.WriteLine("said when all are ticked:" + plain(VaultPane.NewerSaid(dlg.Keep, dlg.Replace)));
                            dlg.Hide();
                        }
                    }
                    // an old file of the same name is not newer than the vault: nothing to ask
                    File.SetLastWriteTimeUtc(partCopy, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                    using (var old = pane.MakeNewerDialog(vault, work, part)) Console.WriteLine("a changed file older than the vault: " + (old == null ? "no question" : old.RowCount + " files asked about"));
                }
            }
            // a check-in does not take an old DXF / PDF / STEP lying in the working folder, and asks about a newer one
            {
                string work = VaultPane.CheckWorkDir, me = Environment.UserName;
                var exported = Vault.List(vault, work, me).Items.FirstOrDefault(i => (i.Owner == "" || i.Mine) && i.Files.Contains("dxf") && i.Files.Contains("pdf")
                    && Vault.WorkState(vault, i.Name, work)["cad"] != "modified");   // not the part the check above has changed
                if (exported == null) Console.WriteLine("check-in window: (no free document with a DXF and a PDF in this vault)");
                else
                {
                    var record = Vault.ReadItem(vault, exported.Name);
                    string dxf = Path.Combine(work, Path.GetFileName(Vault.FilePath(vault, record, "dxf"))), pdf = Path.Combine(work, Path.GetFileName(Vault.FilePath(vault, record, "pdf")));
                    Func<string, string> plain = t => t.Replace(Path.GetFileName(dxf), "<dxf file>").Replace(Path.GetFileName(pdf), "<pdf file>");
                    // an old DXF and a PDF saved by hand lie in the working folder; the vault never put them there
                    foreach (var p in new[] { dxf, pdf }) if (File.Exists(p)) File.SetAttributes(p, FileAttributes.Normal);
                    File.WriteAllText(dxf, "an old export");
                    File.SetLastWriteTimeUtc(dxf, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                    File.WriteAllText(pdf, "saved by hand");
                    File.SetLastWriteTimeUtc(pdf, DateTime.UtcNow.AddHours(1));
                    var state = Vault.WorkState(vault, exported.Name, work);
                    Console.WriteLine("exports lying in the working folder: dxf " + state["dxf"] + ", pdf " + state["pdf"]);
                    using (var dlg = pane.MakeCheckInNewerDialog(vault, work, new[] { exported.Name }))
                    {
                        if (dlg == null) Console.WriteLine("check-in window: (not shown)");
                        else
                        {
                            dlg.StartPosition = FormStartPosition.Manual;
                            dlg.Location = new Point(-32000, -32000);
                            dlg.ShowInTaskbar = false;
                            dlg.Show();
                            Application.DoEvents();
                            Console.WriteLine("check-in window: " + dlg.RowCount + " asked about; ticked: " + dlg.Ticked.Count);
                            for (int i = 0; i < dlg.RowCount; i++) Console.WriteLine("   | " + plain(dlg.RowText(i)));
                            using (var b = new Bitmap(dlg.Width, dlg.Height))
                            {
                                dlg.DrawToBitmap(b, new Rectangle(0, 0, dlg.Width, dlg.Height));
                                b.Save(Path.Combine(outDir, "newer-checkin-dialog.png"), ImageFormat.Png);
                            }
                            Vault.TakeOwnership(vault, exported.Name, me, work);
                            var left = new List<VaultLeft>();
                            var first = Vault.CheckinWork(vault, exported.Name, work, me, "", true, null, null, null, false, dlg.Ticked, left);
                            Console.WriteLine("checked in with nothing ticked: " + (first.Value.Count == 0 ? "no new revision" : string.Join(", ", first.Value)) + ";" + plain(VaultPane.LeftSaid(left)));
                            dlg.TickAll(true);
                            left.Clear();
                            var second = Vault.CheckinWork(vault, exported.Name, work, me, "", false, null, null, null, false, dlg.Ticked, left);
                            Console.WriteLine("checked in with the file ticked: " + (second.Value.Count == 0 ? "no new revision" : string.Join(", ", second.Value)) + ";" + plain(VaultPane.LeftSaid(left)));
                            dlg.Hide();
                        }
                    }
                    using (var again = pane.MakeCheckInNewerDialog(vault, work, new[] { exported.Name })) Console.WriteLine("after that check-in: " + (again == null ? "no question" : again.RowCount + " files asked about"));
                }
            }
            // "Send to RouteFab" writes what it exported into the working folder; the vault changes only at a check-in
            {
                string work = VaultPane.CheckWorkDir, me = Environment.UserName;
                var rowsNow = Vault.List(vault, work, me).Items;
                var part = rowsNow.FirstOrDefault(i => i.Owner == "" && i.Kind != "assembly" && i.Files.Contains("dxf"));
                var asm = rowsNow.FirstOrDefault(i => i.Owner == "" && i.Kind == "assembly" && i.Files.Contains("step"));
                if (part == null || asm == null) Console.WriteLine("send and the vault: (no free part with a DXF and assembly with a STEP in this vault)");
                else
                {
                    Func<string, string> plain = t => t.Replace(work, "<work>").Replace(part.Name, "<part>").Replace(asm.Name, "<assembly>").Replace("\n", " | ").Trim(' ', '|');
                    string dxf = Path.Combine(outDir, "sent.dxf"), stepOfAsm = Path.Combine(outDir, "sent-assembly.step");
                    File.WriteAllText(dxf, "a flat pattern exported by this send");
                    File.WriteAllText(stepOfAsm, "an assembly STEP exported by this send");
                    Func<Dictionary<string, Dictionary<string, string>>> sent = () => new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
                    {
                        { part.Name, new Dictionary<string, string> { { "dxf", dxf } } },
                        { asm.Name, new Dictionary<string, string> { { "step", stepOfAsm } } },
                        { "A PART THE VAULT DOES NOT HOLD", new Dictionary<string, string> { { "dxf", dxf } } },
                    };
                    var asms = new List<string> { asm.Name };
                    // the product has a hidden component, and the data of an older add-in does not say where it sits
                    object withHidden = Json.Read("{\"document\":{\"path\":\"C:\\\\x\\\\" + asm.Name.Replace("\\", "").Replace("\"", "") + ".SLDASM\"},\"components\":[{\"name\":\"a-1\",\"hidden\":false},{\"name\":\"b-1\",\"hidden\":true}]}");
                    object allShown = Json.Read("{\"components\":[{\"name\":\"a-1\",\"hidden\":false}]}");
                    Func<string, int> revOf = n => Vault.I(Vault.ReadItem(Vault.Open(vault.Dir), n), "rev");
                    int partRev = revOf(part.Name), asmRev = revOf(asm.Name);
                    Console.WriteLine("send, no vault set: [" + Exporter.PutExportsIntoWork("", work, sent(), asms, allShown) + "]");
                    string first = plain(Exporter.PutExportsIntoWork(vault.Dir, work, sent(), asms, withHidden));
                    Console.WriteLine("send, an assembly with a hidden component that cannot be put back: written " + (first.Contains("Vault: 2 exported files written into the working folder (<work>): ") ? "both" : "NOT BOTH [" + first + "]")
                        + "; said that the vault waits for the check-in: " + first.Contains("The vault is not changed: they go in with your next check-in.")
                        + "; said of the STEP: " + first.Contains("Vault: the STEP of <assembly> lacks hidden components")
                        + "; the part the vault does not hold is talked about: " + first.Contains("A PART THE VAULT"));
                    Console.WriteLine("   revisions in the vault after the send: part +" + (revOf(part.Name) - partRev) + ", assembly +" + (revOf(asm.Name) - asmRev));
                    var pending = Vault.SentExports(Vault.Open(vault.Dir), work, part.Name);
                    Console.WriteLine("   waiting for the check-in of the part: " + string.Join(", ", pending.Select(e => e.Kind)) + "; the file of the working folder is the export: " + (pending.Count == 1 && File.ReadAllText(pending[0].Path) == File.ReadAllText(dxf))
                        + "; said in the list of the check-in: [" + VaultPane.SentSaid(pending) + "]");
                    Console.WriteLine("the same send again: [" + plain(Exporter.PutExportsIntoWork(vault.Dir, work, sent(), asms, allShown)) + "]");
                    // the check-in is what changes the vault
                    try
                    {
                        Vault.TakeOwnership(Vault.Open(vault.Dir), part.Name, me, work);
                        var done = Vault.CheckinWorkWithSent(Vault.Open(vault.Dir), part.Name, work, me, "after the send");
                        var now = Vault.Open(vault.Dir);
                        Console.WriteLine("check-in after the send: the DXF went in: " + done.Value.Contains("dxf") + "; revision +" + (revOf(part.Name) - partRev)
                            + "; the vault's DXF is the export: " + (File.ReadAllText(Vault.FilePath(now, Vault.ReadItem(now, part.Name), "dxf")) == File.ReadAllText(dxf))
                            + "; still waiting: " + Vault.SentExports(now, work, part.Name).Count);
                    }
                    catch (VaultException ex) { Console.WriteLine("check-in after the send: NOT DONE: " + ex.Message); }
                    // the real product, where the check has it (scripts/vault-ui-check.mjs writes these two files)
                    string dumpFile = Path.Combine(outDir, "send-dump.json"), stepFile = Path.Combine(outDir, "send-step.step");
                    var product = rowsNow.FirstOrDefault(i => pick != "" && i.Name.StartsWith(pick) && i.Files.Contains("step"));
                    if (File.Exists(dumpFile) && File.Exists(stepFile) && product != null)
                    {
                        var latin1 = System.Text.Encoding.GetEncoding(28591);
                        Func<string, int> usages = path => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(path, latin1), "NEXT_ASSEMBLY_USAGE_OCCURRENCE").Count;
                        long size = new FileInfo(stepFile).Length;
                        int before = usages(stepFile);
                        int revBefore = revOf(product.Name);
                        var productFiles = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase) { { product.Name, new Dictionary<string, string> { { "step", stepFile } } } };
                        string told = Exporter.PutExportsIntoWork(vault.Dir, work, productFiles, new List<string> { product.Name }, Json.Read(File.ReadAllText(dumpFile)));
                        var placed = Vault.SentExports(Vault.Open(vault.Dir), work, product.Name);
                        Console.WriteLine("send of the real assembly with 2 hidden components: usages in the working folder's STEP " + before + " -> " + (placed.Count == 1 ? usages(placed[0].Path) : -1)
                            + "; the exported file is untouched: " + (new FileInfo(stepFile).Length == size && usages(stepFile) == before)
                            + "; said of the STEP: " + told.Contains("lacks hidden components") + "; revision +" + (revOf(product.Name) - revBefore));
                    }
                    // an unchanged model exported once more: SolidWorks writes other bytes, the add-in knows it is the same model
                    var sig = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase) { { part.Name, new Dictionary<string, string> { { "dxf", "the model as it is" } } } };
                    var one = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase) { { part.Name, new Dictionary<string, string> { { "dxf", dxf } } } };
                    File.WriteAllText(dxf, "the flat pattern of the model as it is");
                    Exporter.PutExportsIntoWork(vault.Dir, work, one, new List<string>(), allShown, sig, true);
                    File.WriteAllText(dxf, "the same flat pattern, written with other bytes");
                    Console.WriteLine("the same model exported again, other bytes: [" + plain(Exporter.PutExportsIntoWork(vault.Dir, work, one, new List<string>(), allShown, sig, true)) + "]");
                    Console.WriteLine("exported again on purpose (Shift): " + plain(Exporter.PutExportsIntoWork(vault.Dir, work, one, new List<string>(), allShown, sig, false)));
                    var none = new Dictionary<string, Dictionary<string, string>> { { "A PART THE VAULT DOES NOT HOLD", new Dictionary<string, string> { { "dxf", dxf } } } };
                    Console.WriteLine("send of a product the vault does not hold: [" + Exporter.PutExportsIntoWork(vault.Dir, work, none, new List<string>(), allShown) + "]");
                    Console.WriteLine("send, the vault folder is not there: " + (Exporter.PutExportsIntoWork(Path.Combine(outDir, "no such vault"), work, sent(), asms, allShown).Contains("could not be put into the working folder") ? "said, the sending is not stopped" : "NOT SAID"));
                }
            }
            // the vault is a part of the setup a person may leave out; windows open where they were left
            {
                Console.WriteLine("the vault as a part of the setup: nothing written = installed: " + VaultFeature.FromValue(null) + "; 1 = installed: " + VaultFeature.FromValue(1) + "; 0 = left out: " + !VaultFeature.FromValue(0));
                WindowPlace.FileOverride = Path.Combine(outDir, "windows.txt");
                WindowPlace.Reload();
                var screen = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                var here = new System.Drawing.Point(screen.Left + 60, screen.Top + 40);
                WindowPlace.Set("a window", here);
                WindowPlace.Set("a window of a screen that is gone", new System.Drawing.Point(-60000, -60000));
                WindowPlace.Save();
                WindowPlace.Reload();
                var size = new System.Drawing.Size(400, 300);
                Console.WriteLine("window places: kept across a restart: " + (WindowPlace.Get("a window") == here)
                    + "; a place on no screen is not used: " + (WindowPlace.PlaceFor("a window of a screen that is gone", size) == null)
                    + "; a place on this screen is used: " + (WindowPlace.PlaceFor("a window", size) == here));
                WindowPlace.FileOverride = null;
                WindowPlace.Reload();
            }
            host.Hide();
        }
        return 0;
    }
}
