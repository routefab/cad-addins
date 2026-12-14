// What the vault window and the vault administration share: the small pictures of the tree, the preview picture of
// a CAD file (the same one Windows Explorer shows), and the dialogs - a line of text, a project to pick, the vault's
// folders, the check-in list, the information about one document. No SolidWorks types here.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RouteFab.SolidWorks
{
    public static class VaultUi
    {
        // ---------------- the pictures of the tree ----------------
        static ImageList _icons;
        /// <summary>Keys: vault, folder, part, asm, drw, file, none - and each with "-mine" / "-theirs" (the owner's dot).</summary>
        public static ImageList Icons { get { return _icons ?? (_icons = Build()); } }
        static ImageList Build()
        {
            var list = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            foreach (var kind in new[] { "vault", "folder", "part", "asm", "drw", "file", "none" })
                foreach (var mark in new[] { "", "mine", "theirs" })
                    list.Images.Add(kind + (mark == "" ? "" : "-" + mark), Draw(kind, mark));
            return list;
        }
        static Bitmap Draw(string kind, string mark)
        {
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b))
            using (var edge = new Pen(Color.FromArgb(90, 90, 90)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                if (kind == "folder")
                {
                    using (var fill = new SolidBrush(Color.FromArgb(242, 194, 75))) { g.FillRectangle(fill, 1, 2, 6, 3); g.FillRectangle(fill, 1, 4, 14, 10); }
                    using (var dark = new Pen(Color.FromArgb(176, 132, 30))) g.DrawRectangle(dark, 1, 4, 13, 9);
                }
                else if (kind == "vault")
                {
                    using (var fill = new SolidBrush(Color.FromArgb(120, 136, 156))) g.FillRectangle(fill, 2, 1, 12, 14);
                    g.DrawRectangle(edge, 2, 1, 11, 13);
                    g.DrawLine(Pens.White, 3, 5, 12, 5); g.DrawLine(Pens.White, 3, 10, 12, 10);
                    g.DrawLine(Pens.White, 6, 3, 9, 3); g.DrawLine(Pens.White, 6, 8, 9, 8); g.DrawLine(Pens.White, 6, 12, 9, 12);
                }
                else if (kind == "asm")
                {
                    using (var a = new SolidBrush(Color.FromArgb(238, 196, 64))) g.FillRectangle(a, 1, 1, 9, 9);
                    g.DrawRectangle(edge, 1, 1, 8, 8);
                    using (var c = new SolidBrush(Color.FromArgb(250, 224, 130))) g.FillRectangle(c, 6, 6, 9, 9);
                    g.DrawRectangle(edge, 6, 6, 8, 8);
                }
                else if (kind == "drw")
                {
                    g.FillRectangle(Brushes.White, 3, 1, 10, 14);
                    g.DrawRectangle(edge, 3, 1, 9, 13);
                    g.DrawLine(edge, 5, 5, 10, 5); g.DrawLine(edge, 5, 8, 10, 8); g.DrawLine(edge, 5, 11, 8, 11);
                }
                else if (kind == "file")
                {
                    // a sheet with a folded corner: a plain file of any kind
                    var sheet = new[] { new Point(3, 1), new Point(9, 1), new Point(13, 5), new Point(13, 14), new Point(3, 14) };
                    using (var fill = new SolidBrush(Color.FromArgb(232, 240, 250))) g.FillPolygon(fill, sheet);
                    g.DrawPolygon(edge, sheet);
                    g.DrawLine(edge, 9, 1, 9, 5); g.DrawLine(edge, 9, 5, 13, 5);
                }
                else if (kind == "part")
                {
                    using (var fill = new SolidBrush(Color.FromArgb(250, 214, 96))) g.FillRectangle(fill, 2, 3, 12, 10);
                    g.DrawRectangle(edge, 2, 3, 11, 9);
                }
                else
                {
                    using (var fill = new SolidBrush(Color.FromArgb(200, 200, 200))) g.FillEllipse(fill, 3, 3, 10, 10);
                }
                if (mark != "")
                {
                    using (var dot = new SolidBrush(mark == "mine" ? Color.FromArgb(30, 150, 60) : Color.FromArgb(200, 40, 40))) g.FillEllipse(dot, 8, 8, 7, 7);
                    g.DrawEllipse(Pens.White, 8, 8, 7, 7);
                }
            }
            return b;
        }
        public static string IconOf(VaultRow r)
        {
            return (r.Kind == "assembly" ? "asm" : r.Kind == Vault.PlainKind ? "file" : "part") + (r.Owner == "" ? "" : r.Mine ? "-mine" : "-theirs");
        }

        /// <summary>The tree nodes of the projects ("A", "A/B" -> A with B inside); <paramref name="made"/> maps path -> node.</summary>
        public static void FillProjects(TreeNodeCollection roots, IEnumerable<string> projects, Dictionary<string, TreeNode> made)
        {
            foreach (var path in projects.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string walk = "";
                TreeNodeCollection level = roots;
                foreach (var part in path.Split('/'))
                {
                    walk = walk == "" ? part : walk + "/" + part;
                    TreeNode node;
                    if (!made.TryGetValue(walk, out node))
                    {
                        node = new TreeNode(part) { Tag = "p:" + walk, ImageKey = "folder", SelectedImageKey = "folder" };
                        level.Add(node);
                        made[walk] = node;
                    }
                    level = node.Nodes;
                }
            }
        }

        // ---------------- the preview picture ----------------
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr handle);

        /// <summary>The picture Windows Explorer shows for the file - for a SolidWorks file its saved preview (SolidWorks
        /// or eDrawings supplies it). null when Windows has none.</summary>
        public static Bitmap Thumbnail(string path, int size)
        {
            IShellItemImageFactory factory = null;
            IntPtr handle = IntPtr.Zero;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) != 0 || factory == null) return null;
                const int thumbnailOnly = 0x8;   // no file-type icon instead: an icon is not a preview
                if (factory.GetImage(new SIZE { cx = size, cy = size }, thumbnailOnly, out handle) != 0 || handle == IntPtr.Zero) return null;
                return Image.FromHbitmap(handle);
            }
            catch { return null; }
            finally
            {
                if (handle != IntPtr.Zero) DeleteObject(handle);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        // ---------------- small dialogs ----------------
        static Form Dialog(string title, int width, int height)
        {
            var f = new Form
            {
                Text = title, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.Sizable, MinimizeBox = false, MaximizeBox = false,
                ShowInTaskbar = false, Font = SystemFonts.MessageBoxFont, ClientSize = new Size(width, height), MinimumSize = new Size(Math.Min(width, 320), Math.Min(height, 160)),
            };
            if (Branding.AppIcon != null) f.Icon = Branding.AppIcon;
            WindowPlace.Remember(f, "vault-dialog-" + title);
            return f;
        }
        static FlowLayoutPanel Buttons(Form f, string okText, out Button ok)
        {
            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            ok = new Button { Text = okText, DialogResult = DialogResult.OK, Width = 110 };
            bar.Controls.Add(cancel); bar.Controls.Add(ok);
            f.AcceptButton = ok; f.CancelButton = cancel;
            return bar;
        }

        /// <summary>One line (or a few) of text from the person; null = cancelled.</summary>
        public static string Ask(IWin32Window owner, string title, string label, string initial = "", bool lines = false)
        {
            using (var f = Dialog(title, 440, lines ? 220 : 130))
            {
                Button ok;
                var box = new TextBox { Text = initial ?? "", Dock = DockStyle.Fill, Multiline = lines, AcceptsReturn = lines, ScrollBars = lines ? ScrollBars.Vertical : ScrollBars.None };
                var top = new Label { Text = label, Dock = DockStyle.Top, AutoSize = false, Height = 36, Padding = new Padding(8, 10, 8, 0) };
                var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 4) };
                body.Controls.Add(box);
                f.Controls.Add(body); f.Controls.Add(top); f.Controls.Add(Buttons(f, "OK", out ok));
                if (lines) f.AcceptButton = null;
                f.Shown += (o, e) => { box.Focus(); box.SelectAll(); };
                return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
            }
        }

        public const string NoProject = "(no project)";

        /// <summary>A project from the tree; "" = no project; null = cancelled.</summary>
        public static string PickProject(IWin32Window owner, string title, IEnumerable<string> projects, string current, bool allowNone = true)
        {
            using (var f = Dialog(title, 380, 420))
            {
                Button ok;
                var tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ImageList = Icons };
                var made = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
                if (allowNone) tree.Nodes.Add(new TreeNode(NoProject) { Tag = "p:", ImageKey = "none", SelectedImageKey = "none" });
                FillProjects(tree.Nodes, projects, made);
                tree.ExpandAll();
                TreeNode now;
                if (made.TryGetValue(current ?? "", out now)) tree.SelectedNode = now; else if (tree.Nodes.Count > 0) tree.SelectedNode = tree.Nodes[0];
                var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
                body.Controls.Add(tree);
                f.Controls.Add(body); f.Controls.Add(Buttons(f, "OK", out ok));
                tree.NodeMouseDoubleClick += (o, e) => { f.DialogResult = DialogResult.OK; };
                if (f.ShowDialog(owner) != DialogResult.OK || tree.SelectedNode == null) return null;
                return ((string)tree.SelectedNode.Tag).Substring(2);
            }
        }

        /// <summary>A row: label, a text box that fills the width, a "..." button that picks a folder.</summary>
        public static TextBox FolderRow(TableLayoutPanel grid, int row, string label, string value, string pickTitle)
        {
            var box = new TextBox { Text = value ?? "", Dock = DockStyle.Fill, Margin = new Padding(3, 4, 3, 3) };
            var pick = new Button { Text = "...", Width = 32, Margin = new Padding(0, 3, 3, 3) };
            pick.Click += (o, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = pickTitle, ShowNewFolderButton = true })
                {
                    try { if (Directory.Exists(box.Text.Trim())) d.SelectedPath = box.Text.Trim(); } catch { }
                    if (d.ShowDialog(grid.FindForm()) == DialogResult.OK) box.Text = d.SelectedPath;
                }
            };
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, row);
            grid.Controls.Add(box, 1, row);
            grid.Controls.Add(pick, 2, row);
            return box;
        }
        public static string DefaultWorkDir { get { return AppFolders.DefaultWorkDir; } }

        /// <summary>Where the vault is and where this person's working copies go. Saves the two settings; true = saved.
        /// A folder without a vault can be turned into a new, empty one.</summary>
        public static bool EditFolders(IWin32Window owner)
        {
            var s = Settings.Load();
            using (var f = Dialog("Vault options", 620, 250))
            {
                Button ok;
                var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, AutoSize = true, Padding = new Padding(10, 10, 10, 0) };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var vaultBox = FolderRow(grid, 0, "Vault folder:", s.PDM_VAULT, "The folder of the vault (shared by everyone who works with it)");
                var workBox = FolderRow(grid, 1, "Working folder:", (s.PDM_WORKDIR ?? "").Trim() == "" ? DefaultWorkDir : s.PDM_WORKDIR, "Your working folder: the copies of the files you open from the vault");
                var help = new Label
                {
                    Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 0), ForeColor = SystemColors.GrayText,
                    Text = "The vault folder holds every document with all its revisions; its files are read-only and are never edited there. "
                         + "It is the same folder for everyone, usually on a network drive.\n\n"
                         + "The working folder is yours alone, on this computer: a document you open from the vault is copied there, and that copy is what SolidWorks opens.",
                };
                f.Controls.Add(help); f.Controls.Add(grid); f.Controls.Add(Buttons(f, "Save", out ok));
                for (;;)
                {
                    if (f.ShowDialog(owner) != DialogResult.OK) return false;
                    string vaultDir = vaultBox.Text.Trim(), workDir = workBox.Text.Trim();
                    try
                    {
                        if (vaultDir != "" && !File.Exists(Path.Combine(vaultDir, "vault.json")))
                        {
                            if (MessageBox.Show(owner, "There is no vault in\n" + vaultDir + "\n\nMake a new, empty vault there?", "Vault options", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) continue;
                            Vault.Open(vaultDir, true, "My Vault");
                        }
                        if (workDir != "") Directory.CreateDirectory(workDir);
                        if (vaultDir != "" && workDir != "" && Path.GetFullPath(workDir).TrimEnd('\\').StartsWith(Path.GetFullPath(vaultDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                        {
                            MessageBox.Show(owner, "The working folder cannot be inside the vault folder.", "Vault options", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            continue;
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(owner, ex.Message, "Vault options", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        continue;
                    }
                    s = Settings.Load();
                    s.PDM_VAULT = vaultDir;
                    s.PDM_WORKDIR = string.Equals(workDir, DefaultWorkDir, StringComparison.OrdinalIgnoreCase) ? "" : workDir;
                    s.Save();
                    return true;
                }
            }
        }
    }

    /// <summary>One document of the check-in list.</summary>
    public sealed class VaultCheckInDoc
    {
        public string Name = "", CadPath = "", DrawingPath = "";
        /// <summary>new | changed | same | theirs | denied</summary>
        public string State = "new";
        public string Says = "";          // the state in words
        public string Revision = "";      // what it has now ("" for a new one)
        public bool IsAssembly, Picked;
        public VaultEntry Entry;          // the data and the structure, as read from the CAD system
        public string CadVersion = "";    // the release the working copy is saved in, when there is no Entry ("" = not asked)
    }

    /// <summary>The check-in list, as Workgroup PDM showed it: every document of what is open, what will happen to
    /// each, the project for the new ones, the note, the revision.</summary>
    public sealed class VaultCheckInDialog : Form
    {
        readonly ListView _list = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
        readonly ComboBox _project = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        readonly TextBox _note = new TextBox { Dock = DockStyle.Fill };
        readonly CheckBox _keep = new CheckBox { Text = "Keep ownership after the check-in", AutoSize = true };
        readonly CheckBox _major = new CheckBox { Text = "Start the next letter (A-03 becomes B-01)", AutoSize = true };
        readonly List<VaultCheckInDoc> _docs;
        bool _filling;

        /// <summary>new and changed documents go in; "release" = unchanged and yours, only the ownership is given back.</summary>
        static bool CanGoIn(VaultCheckInDoc d) { return d.State == "new" || d.State == "changed" || d.State == "release"; }
        public string Project { get { return _project.SelectedIndex <= 0 ? "" : (string)_project.SelectedItem; } }
        public string Note { get { return _note.Text.Trim(); } }
        public bool Keep { get { return _keep.Checked; } }
        public bool Major { get { return _major.Checked; } }

        public VaultCheckInDialog(string title, List<VaultCheckInDoc> docs, IEnumerable<string> projects, string project)
        {
            _docs = docs;
            Text = "Check in - " + title;
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-check-in");   // it opens where it was left
            MinimizeBox = false; ShowInTaskbar = false;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(760, 480);
            MinimumSize = new Size(520, 320);
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;
            _list.Columns.Add("Document", 330); _list.Columns.Add("Revision", 110); _list.Columns.Add("What happens", 290);
            _list.SmallImageList = VaultUi.Icons;
            _filling = true;
            foreach (var d in docs)
            {
                bool can = CanGoIn(d);
                var row = new ListViewItem(new[] { d.Name, d.Revision, d.Says }) { Tag = d, Checked = can, ImageKey = d.IsAssembly ? "asm" : "part", ToolTipText = d.CadPath };
                if (!can) row.ForeColor = SystemColors.GrayText;
                _list.Items.Add(row);
            }
            _filling = false;
            // a document that cannot go in cannot be ticked
            _list.ItemCheck += (o, e) => { if (!_filling && !CanGoIn((VaultCheckInDoc)_list.Items[e.Index].Tag)) e.NewValue = CheckState.Unchecked; };
            _project.Items.Add(VaultUi.NoProject);
            foreach (var p in projects) _project.Items.Add(p);
            int at = _project.Items.IndexOf(project ?? "");
            _project.SelectedIndex = at > 0 ? at : (_project.Items.Count > 1 && docs.Any(d => d.State == "new") ? -1 : 0);

            var grid = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, AutoSize = true, Padding = new Padding(8, 6, 8, 0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.Controls.Add(new Label { Text = "Project for the new documents:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, 0);
            grid.Controls.Add(_project, 1, 0);
            grid.Controls.Add(new Label { Text = "What changed:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, 1);
            grid.Controls.Add(_note, 1, 1);
            var ticks = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
            ticks.Controls.Add(_keep); ticks.Controls.Add(_major);
            grid.Controls.Add(ticks, 1, 2);
            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            var ok = new Button { Text = "Check in", Width = 110 };
            bar.Controls.Add(cancel); bar.Controls.Add(ok);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 8, 8, 0) };
            body.Controls.Add(_list);
            Controls.Add(body); Controls.Add(grid); Controls.Add(bar);
            AcceptButton = ok; CancelButton = cancel;
            bool anyNew = docs.Any(d => d.State == "new");
            _project.Enabled = anyNew;
            ok.Click += (o, e) =>
            {
                foreach (ListViewItem row in _list.Items) ((VaultCheckInDoc)row.Tag).Picked = row.Checked;
                if (!_docs.Any(d => d.Picked)) { MessageBox.Show(this, "Nothing is ticked.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (_docs.Any(d => d.Picked && d.State == "new") && _project.SelectedIndex < 0) { MessageBox.Show(this, "Pick the project the new documents go into.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                DialogResult = DialogResult.OK;
            };
        }
    }
}
