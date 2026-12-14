// The vault's documents in the Connector: the same tree the CAD add-ins show, for a person who does not have the CAD
// program open. It is a part of the Connector's own window (a tab beside the bills of materials), not a window of its
// own. A document is looked at here (its flat pattern as a picture, its drawing, its 3D model), opened by
// its CAD program in the working folder under the vault's rules, taken and given back. Any other file (a calculation,
// a specification, a text file) is added here to what is chosen in the tree. With a part or an assembly chosen it
// goes with that document, without taking it, and stands in the list of its files. With a folder chosen it goes into
// the folder and is a document of the vault there, under the same rules as any: opened as a copy in the working
// folder, taken, checked in and given back. Anyone who sees a document may write a note.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using RouteFab.SolidWorks;

namespace RouteFab.Connector
{
    public class VaultFilesPanel : UserControl
    {
        /// <summary>The title of the messages this view shows.</summary>
        const string Caption = "Vault documents";
        readonly Label _banner = new Label { Dock = DockStyle.Top, Height = 26, Padding = new Padding(10, 6, 10, 0), AutoEllipsis = true };
        readonly TextBox _find = new TextBox { Dock = DockStyle.Fill };
        readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ImageList = VaultUi.Icons, ShowNodeToolTips = true };
        readonly Label _title = new Label { Dock = DockStyle.Top, Height = 28, Padding = new Padding(8, 6, 8, 0), AutoEllipsis = true };
        readonly Label _facts = new Label { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 2, 8, 0), AutoEllipsis = true };
        readonly Label _descr = new Label { Dock = DockStyle.Top, Height = 22, Padding = new Padding(8, 2, 8, 0), AutoEllipsis = true, ForeColor = SystemColors.GrayText };
        readonly ListView _files = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
        readonly PictureBox _picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.White };
        readonly Label _noPicture = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, BackColor = Color.White };
        readonly Panel _preview = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
        StepViewBox _model;   // the 3D view in the place of the picture, made when a 3D model is first chosen
        readonly Button _open = new Button { Text = "Open in CAD", AutoSize = true };
        readonly Button _view = new Button { Text = "View file", AutoSize = true };
        readonly Button _folder = new Button { Text = "Show in working folder", AutoSize = true };
        readonly Button _take = new Button { Text = "Take ownership", AutoSize = true };
        readonly Button _release = new Button { Text = "Release ownership", AutoSize = true };
        readonly Button _checkin = new Button { Text = "Check in", AutoSize = true };
        readonly Button _refresh = new Button { Text = "Refresh", AutoSize = true };
        readonly ListBox _history = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        readonly ListBox _notes = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        readonly ListBox _usedIn = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        readonly Button _fileAdd = new Button { Text = "Add file...", AutoSize = true };
        readonly Button _fileRemove = new Button { Text = "Remove file", AutoSize = true };
        readonly Label _fileHint = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 8, 3, 3) };
        /// <summary>What a file added to a document is called in the list of the document's files.</summary>
        const string AddedWord = "Added file";
        readonly Button _noteAdd = new Button { Text = "Add note...", AutoSize = true };
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };

        static readonly Dictionary<string, string> KindWord = new Dictionary<string, string>
        {
            { "cad", "CAD model" }, { "f3d", "Fusion archive" }, { "drw", "CAD drawing" }, { "step", "3D model (STEP)" }, { "dxf", "Flat pattern (DXF)" }, { "pdf", "Drawing (PDF)" }, { "file", "File" },
        };
        static readonly Dictionary<string, string> DocWord = new Dictionary<string, string>
        {
            { "assembly", "Assembly" }, { "sheet", "Sheet metal part" }, { "profile", "Tube / profile" }, { "purchased", "Purchased part" }, { "machined", "Machined part" }, { "other", "Part" }, { "file", "File" },
        };
        static readonly Dictionary<string, string> WorkWord = new Dictionary<string, string>
        {
            { "none", "" }, { "current", "same as the vault" }, { "modified", "changed here" }, { "outdated", "the vault has a newer one" }, { "busy", "open in another program" },
        };

        readonly string _fixedVault, _fixedWork;
        VaultRef _vault;
        VaultList _list = new VaultList();
        Dictionary<string, VaultRow> _byKey = new Dictionary<string, VaultRow>();
        string _workDir = "";
        VaultRow _row;
        /// <summary>The folder (project path) chosen in the tree; null when a document, or nothing, is chosen. "" = the folder of documents that are in no project.</summary>
        string _folderPath;
        static string Me { get { return Environment.UserName; } }

        /// <param name="vaultDir">a vault other than the one in the settings (the window check uses a copy); null = the settings</param>
        /// <param name="workDir">a working folder other than the one in the settings; null = the settings</param>
        public VaultFilesPanel(string vaultDir = null, string workDir = null)
        {
            _fixedVault = vaultDir; _fixedWork = workDir;
            Font = SystemFonts.MessageBoxFont;
            _title.Font = new Font(Font.FontFamily, Font.Size + 2.5f, FontStyle.Bold);

            // left: search and the tree
            var findRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 30, ColumnCount = 2, Padding = new Padding(6, 4, 6, 0) };
            findRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            findRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            findRow.Controls.Add(new Label { Text = "Find:", AutoSize = true, Margin = new Padding(0, 5, 6, 0) }, 0, 0);
            findRow.Controls.Add(_find, 1, 0);
            var left = new Panel { Dock = DockStyle.Fill };
            left.Controls.Add(_tree); left.Controls.Add(findRow);

            // right: the document
            foreach (var c in new[] { new { n = "File", w = 235 }, new { n = "What it is", w = 125 }, new { n = "Revision", w = 60 }, new { n = "In the working folder", w = 150 } })
                _files.Columns.Add(c.n, c.w);
            _preview.Controls.Add(_picture); _preview.Controls.Add(_noPicture);
            // under the list of files: adding a file to what is chosen in the tree, and taking an added file away
            var fileBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, WrapContents = false };
            fileBar.Controls.AddRange(new Control[] { _fileAdd, _fileRemove, _fileHint });
            var filesPanel = new Panel { Dock = DockStyle.Fill };
            filesPanel.Controls.Add(_files); filesPanel.Controls.Add(fileBar);
            var mid = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            mid.Panel1.Controls.Add(filesPanel); mid.Panel2.Controls.Add(_preview);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6, 6, 6, 0), WrapContents = false };
            buttons.Controls.AddRange(new Control[] { _open, _view, _folder, new Label { Width = 14 }, _take, _release, _checkin, new Label { Width = 14 }, _refresh });
            // notes: the list and "Add note"
            var noteBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, WrapContents = false };
            noteBar.Controls.Add(_noteAdd);
            var notePanel = new Panel { Dock = DockStyle.Fill };
            notePanel.Controls.Add(_notes); notePanel.Controls.Add(noteBar);
            var tabs = new TabControl { Dock = DockStyle.Bottom, Height = 190 };
            foreach (var t in new[] { new { n = "History", c = (Control)_history }, new { n = "Notes", c = (Control)notePanel }, new { n = "Used in", c = (Control)_usedIn } })
            {
                var page = new TabPage(t.n) { Padding = new Padding(4) };
                page.Controls.Add(t.c);
                tabs.TabPages.Add(page);
            }
            var right = new Panel { Dock = DockStyle.Fill };
            right.Controls.Add(mid); right.Controls.Add(buttons); right.Controls.Add(tabs);
            right.Controls.Add(_descr); right.Controls.Add(_facts); right.Controls.Add(_title);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            split.Panel1.Controls.Add(left); split.Panel2.Controls.Add(right);
            Controls.Add(split); Controls.Add(_banner); Controls.Add(_status);
            // the dividers are placed once the view has its size
            Load += (o, e) => { try { split.SplitterDistance = 320; mid.SplitterDistance = Math.Max(200, mid.Width - 270); } catch { } };

            _find.TextChanged += (o, e) => FillTree();
            _tree.AfterSelect += (o, e) => { _folderPath = FolderOf(e.Node); ShowDocument(RowOf(e.Node)); };
            _tree.NodeMouseDoubleClick += (o, e) => { if (RowOf(e.Node) != null && e.Node.Nodes.Count == 0) Open(); };
            _files.SelectedIndexChanged += (o, e) => { Enable(); ShowPicture(); };
            _files.DoubleClick += (o, e) => ViewFile();
            _open.Click += (o, e) => Open();
            _view.Click += (o, e) => ViewFile();
            _folder.Click += (o, e) => ShowInFolder();
            _take.Click += (o, e) => Guarded(() => { Vault.TakeOwnership(_vault, _row.Name, Me, _workDir); Say("\"" + _row.Name + "\" is yours to change."); });
            _release.Click += (o, e) => Guarded(() => { Vault.ReleaseOwnership(_vault, _row.Name, Me, false, _workDir); Say("\"" + _row.Name + "\" is released."); });
            _checkin.Click += (o, e) => CheckIn();
            _refresh.Click += (o, e) => Reload();
            // "Used in": the right button on a product opens a menu; "Open in the tree" goes to that product in the tree
            var usedMenu = new ContextMenuStrip();
            usedMenu.Items.Add("Open in the tree", null, (o, e) => { var used = _usedIn.SelectedItem as UsedInRow; if (used != null) GoTo(used.Row); });
            usedMenu.Opening += (o, e) => { e.Cancel = !(_usedIn.SelectedItem is UsedInRow); };   // no menu beside the rows
            _usedIn.ContextMenuStrip = usedMenu;
            _usedIn.MouseDown += (o, e) =>
            {
                // the right button picks the row under it first (a list does not do that by itself)
                if (e.Button == MouseButtons.Right) _usedIn.SelectedIndex = _usedIn.IndexFromPoint(e.Location);
            };
            _fileAdd.Click += (o, e) => AddFiles();
            _fileRemove.Click += (o, e) => RemoveFile();
            _noteAdd.Click += (o, e) => AddNote();
            _picture.SizeChanged += (o, e) => ShowPicture();
            // The view is shown at once, saying that the vault is being read; the list is filled right after that
            // first picture of it (a timer waits for the painting, which a queued call would not).
            _banner.Text = "Reading the vault...";
            Enable();
            var first = new Timer { Interval = 1 };
            first.Tick += (o, e) =>
            {
                first.Stop(); first.Dispose();
                if (IsDisposed) return;
                Cursor = Cursors.WaitCursor;
                try { Reload(); } finally { Cursor = Cursors.Default; }
            };
            Load += (o, e) => first.Start();
        }

        void Say(string text) { _status.Text = text; }

        /// <summary>Runs a change of the vault, says what the vault answered and reads the list again.</summary>
        void Guarded(Action act)
        {
            if (_row == null || _vault == null) return;
            string name = _row.Name;
            try { act(); }
            catch (VaultException ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            string said = _status.Text;
            Reload(name);
            if (said != "") Say(said);
        }

        // ---------------- the list ----------------
        void Reload(string select = null)
        {
            if (select == null && _row != null) select = _row.Name;
            _vault = null; _list = new VaultList(); _byKey = new Dictionary<string, VaultRow>();
            var clock = Stopwatch.StartNew();
            try
            {
                var s = Settings.Load();
                string dir = _fixedVault ?? (s.PDM_VAULT ?? "").Trim();
                _workDir = _fixedWork ?? ((s.PDM_WORKDIR ?? "").Trim() != "" ? s.PDM_WORKDIR.Trim() : VaultUi.DefaultWorkDir);
                if (dir == "") _banner.Text = "No vault is set. Choose the vault folder in \"Vault administration\".";
                else
                {
                    _vault = Vault.Open(dir);
                    _list = Vault.List(_vault, _workDir, Me);
                    foreach (var r in _list.Items) _byKey[r.Key] = r;
                    _banner.Text = (_list.Name == "" ? "Vault" : _list.Name) + "  -  " + dir + "      Working folder: " + _workDir;
                }
            }
            catch (Exception ex) { _banner.Text = "The vault cannot be opened: " + ex.Message; }
            FillTree(select);
            // how long the reading took is said: a slow disk or a growing vault is then seen as a number
            Say(_vault == null ? "" : _list.Items.Count + " documents   (read in " + (clock.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s)");
        }

        static string NodeText(VaultRow r) { return r.Name + (r.Label == "" ? "" : "   " + r.Label); }
        static string Tip(VaultRow r)
        {
            return (DocWord.ContainsKey(r.Kind) ? DocWord[r.Kind] : "Part") + (r.Owner == "" ? "" : r.Mine ? "  -  yours" : "  -  owned by " + r.Owner)
                + (r.Work == "" || r.Work == "none" || !WorkWord.ContainsKey(r.Work) || WorkWord[r.Work] == "" ? "" : "  -  working copy: " + WorkWord[r.Work]);
        }
        TreeNode NodeOf(VaultRow r, string text)
        {
            string icon = VaultUi.IconOf(r);
            return new TreeNode(text) { Tag = r, ImageKey = icon, SelectedImageKey = icon, ToolTipText = Tip(r) };
        }
        static VaultRow RowOf(TreeNode n) { return n == null ? null : n.Tag as VaultRow; }
        /// <summary>The project path of a folder node ("" = the folder of documents in no project); null for any other node.</summary>
        static string FolderOf(TreeNode n)
        {
            string tag = n == null ? null : n.Tag as string;
            return tag != null && tag.StartsWith("p:") ? tag.Substring(2) : null;
        }
        static bool Plain(VaultRow r) { return r != null && r.Kind == Vault.PlainKind; }

        /// <summary>The tree: projects, in each every document of that project with what it is made of under it - a
        /// document is found in its project whether or not an assembly uses it. Documents without a project are in a
        /// folder of their own. A file of any kind stands in the folder it was put into, after the parts. With a
        /// search text - a flat list of the documents whose name or number has it.</summary>
        void FillTree(string select = null)
        {
            if (select == null && _row != null) select = _row.Name;
            string find = _find.Text.Trim();
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            TreeNode chosen = null;
            if (find != "")
            {
                foreach (var r in _list.Items.Where(x => Has(x.Name, find) || Has(x.Number, find)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var n = NodeOf(r, NodeText(r));
                    _tree.Nodes.Add(n);
                    if (r.Name == select) chosen = n;
                }
            }
            else
            {
                var made = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
                VaultUi.FillProjects(_tree.Nodes, _list.Projects, made);
                TreeNode loose = null;
                // in a folder: assemblies, then parts, then plain files, each by name
                foreach (var r in _list.Items.OrderBy(x => x.Kind == "assembly" ? 0 : Plain(x) ? 2 : 1).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    TreeNode home;
                    if (r.Project == "" || !made.TryGetValue(r.Project, out home))
                    {
                        if (loose == null) loose = new TreeNode(VaultUi.NoProject) { Tag = "p:", ImageKey = "folder", SelectedImageKey = "folder", ForeColor = SystemColors.GrayText };
                        home = loose;
                    }
                    var n = NodeOf(r, NodeText(r));
                    home.Nodes.Add(n);
                    AddChildren(n, r, new HashSet<string> { r.Key });
                    if (r.Name == select) chosen = n;
                }
                if (loose != null) { _tree.Nodes.Add(loose); loose.Expand(); }
                foreach (var p in made.Values) p.Expand();
            }
            _tree.EndUpdate();
            if (chosen == null && _tree.Nodes.Count > 0) chosen = FirstDocument(_tree.Nodes);
            if (chosen != null) { _tree.SelectedNode = chosen; chosen.EnsureVisible(); }
            _folderPath = FolderOf(chosen);
            ShowDocument(RowOf(chosen));
        }
        static TreeNode FirstDocument(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                if (RowOf(n) != null) return n;
                var inside = FirstDocument(n.Nodes);
                if (inside != null) return inside;
            }
            return null;
        }
        void AddChildren(TreeNode node, VaultRow r, HashSet<string> above)
        {
            foreach (var c in r.Children.OrderBy(x => r.ChildNames.ContainsKey(x.Key) ? r.ChildNames[x.Key] : x.Key, StringComparer.OrdinalIgnoreCase))
            {
                VaultRow child;
                string qty = c.Value == 1 ? "" : c.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " x  ";
                if (!_byKey.TryGetValue(c.Key, out child))
                {
                    // a component the vault does not hold (or this person may not see): shown, but not a document
                    node.Nodes.Add(new TreeNode(qty + (r.ChildNames.ContainsKey(c.Key) ? r.ChildNames[c.Key] : c.Key)) { ImageKey = "none", SelectedImageKey = "none", ForeColor = SystemColors.GrayText, ToolTipText = "not in the vault" });
                    continue;
                }
                var n = NodeOf(child, qty + NodeText(child));
                node.Nodes.Add(n);
                if (above.Contains(child.Key)) continue;            // a document inside itself: shown once, not followed
                var deeper = new HashSet<string>(above) { child.Key };
                AddChildren(n, child, deeper);
            }
        }
        static bool Has(string text, string part) { return (text ?? "").IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

        // ---------------- one document ----------------
        void ShowDocument(VaultRow r)
        {
            _row = r;
            _files.Items.Clear(); _history.Items.Clear(); _notes.Items.Clear(); _usedIn.Items.Clear();
            if (r == null)
            {
                _title.Text = ""; _facts.Text = _vault == null ? "" : "Choose a document in the tree."; _descr.Text = "";
                if (_vault != null && _folderPath != null)
                {
                    // a folder: what it is and how much is in it
                    string path = _folderPath;
                    int inside = _list.Items.Count(x => path == "" ? !_list.Projects.Contains(x.Project, StringComparer.OrdinalIgnoreCase) : string.Equals(x.Project, path, StringComparison.OrdinalIgnoreCase));
                    _title.Text = path == "" ? VaultUi.NoProject : Vault.LeafProject(path);
                    _facts.Text = (path == "" ? "Documents that are in no project" : "Project " + path) + "\n" + inside + (inside == 1 ? " document" : " documents") + " in this folder";
                    _descr.Text = path == "" ? "" : Vault.ProjectDescription(_vault, path);
                }
                Enable(); ShowPicture();
                return;
            }
            _title.Text = r.Name;
            string owner = r.Owner == "" ? "nobody owns it" : r.Mine ? "yours since " + When(r.OwnerSince) : "owned by " + r.Owner + " since " + When(r.OwnerSince);
            _facts.Text = (DocWord.ContainsKey(r.Kind) ? DocWord[r.Kind] : "Part") + (r.Number == "" ? "" : "   number " + r.Number) + "   revision " + (r.Label == "" ? r.Rev.ToString() : r.Label)
                + (r.Project == "" ? "" : "   project " + r.Project) + "\n" + owner + (r.Access == "write" ? "" : "   (you may only look)") + (r.UpdatedAt == "" ? "" : "   last change " + When(r.UpdatedAt));
            _descr.Text = r.Description;
            var record = Vault.ReadItem(_vault, r.Name);
            var work = Vault.WorkState(_vault, r.Name, _workDir);
            foreach (var kind in r.Files)
            {
                var f = Vault.D(Vault.D(record["files"])[kind]);
                string state;
                var item = new ListViewItem(new[] { Vault.S(f, "name"), KindWord.ContainsKey(kind) ? KindWord[kind] : kind, Vault.LabelAt(record, Math.Max(1, Vault.I(f, "rev"))),
                    work.TryGetValue(kind, out state) && WorkWord.ContainsKey(state) ? WorkWord[state] : "" }) { Tag = kind };
                _files.Items.Add(item);
            }
            // the flat pattern is what a person most often wants to see: it is chosen first
            int first = r.Files.IndexOf("dxf") >= 0 ? r.Files.IndexOf("dxf") : r.Files.IndexOf("cad") >= 0 ? r.Files.IndexOf("cad") : r.Files.Count > 0 ? 0 : -1;
            if (first >= 0) _files.Items[first].Selected = true;
            // the files added to the document stand in the same list, after the files made from its model
            foreach (var a in Vault.Attachments(record))
                _files.Items.Add(new ListViewItem(new[] { a.Name, AddedWord, "", "" })
                    { Tag = a, ToolTipText = "Added by " + a.By + " on " + When(a.At) + ",  " + SizeText(a.Bytes) + (a.Note == "" ? "" : "\n" + a.Note) });
            foreach (var h in r.History) _history.Items.Add(h);
            foreach (var n in r.Notes) _notes.Items.Add(n);
            foreach (var user in _list.Items.Where(x => x.Children.Any(c => c.Key == r.Key)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                _usedIn.Items.Add(new UsedInRow { Row = user, Text = user.Name + "   " + user.Label + "   x " + user.Children.First(c => c.Key == r.Key).Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) });
            Enable(); ShowPicture();
        }
        /// <summary>A row of "Used in": the product that uses the shown document, and what the row says.</summary>
        sealed class UsedInRow
        {
            public VaultRow Row;
            public string Text = "";
            public override string ToString() { return Text; }
        }

        /// <summary>Goes to that document in the tree: to its own place in its project, not to a place where another
        /// product uses it. A search that hides it is cleared.</summary>
        void GoTo(VaultRow r)
        {
            if (r == null) return;
            var node = OwnNode(_tree.Nodes, r.Key);
            if (node == null && _find.Text.Trim() != "") { _find.Text = ""; node = OwnNode(_tree.Nodes, r.Key); }   // the tree is filled again without the search
            if (node == null) return;
            _tree.SelectedNode = node;
            node.EnsureVisible();
            _tree.Focus();
        }
        /// <summary>The node of that document that stands in a folder (or at the top), not under another document.</summary>
        static TreeNode OwnNode(TreeNodeCollection nodes, string key)
        {
            foreach (TreeNode n in nodes)
            {
                var row = RowOf(n);
                if (row != null) { if (row.Key == key) return n; continue; }   // a document: what is under it is not its own place
                var inside = OwnNode(n.Nodes, key);
                if (inside != null) return inside;
            }
            return null;
        }

        static string SizeText(long bytes)
        {
            return bytes >= 1048576 ? (bytes / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB" : Math.Max(1, bytes / 1024) + " KB";
        }
        static string When(string iso) { return iso != null && iso.Length >= 16 ? iso.Substring(0, 10) + " " + iso.Substring(11, 5) : (iso ?? ""); }
        /// <summary>The kind of the chosen file of the document ("" = none chosen, or an added file is chosen).</summary>
        string SelectedKind { get { return _files.SelectedItems.Count > 0 ? (_files.SelectedItems[0].Tag as string ?? "") : ""; } }
        /// <summary>The chosen file that was added to the document, or null.</summary>
        VaultAttachment SelectedAdded { get { return _files.SelectedItems.Count > 0 ? _files.SelectedItems[0].Tag as VaultAttachment : null; } }
        string AddedPath(VaultAttachment a) { return _row == null || a == null ? "" : Vault.AttachmentPath(_vault, Vault.ReadItem(_vault, _row.Name), a.Name); }
        /// <summary>How the chosen file is looked at: a plain file by what its name says it is (a flat pattern, a 3D
        /// model), any other plain file as a file the program of Windows opens.</summary>
        string LookKind
        {
            get
            {
                string kind = SelectedKind;
                if (kind != Vault.PlainKind || _row == null) return kind;
                string ext = Path.GetExtension(_row.Name).ToLowerInvariant();
                return ext == ".dxf" ? "dxf" : ext == ".step" || ext == ".stp" ? "step" : Vault.PlainKind;
            }
        }
        /// <summary>Where "Add file..." puts a file: "d:&lt;name&gt;" - with the chosen part or assembly, in the list of
        /// its files; "p:&lt;project path&gt;" - into the chosen folder (with a plain file chosen: into the folder it is
        /// in); null = nowhere (nothing is chosen, or this person may not write there).</summary>
        public string AddsTo
        {
            get
            {
                if (_vault == null) return null;
                if (_row != null && !Plain(_row)) return _row.Access == "write" ? "d:" + _row.Name : null;
                string path = _row != null ? _row.Project : _folderPath;
                return path != null && Vault.AccessOf(_vault, Me, path).CanWrite ? "p:" + path : null;
            }
        }
        string VaultPath(string kind)
        {
            if (_row == null || kind == "") return "";
            return Vault.FilePath(_vault, Vault.ReadItem(_vault, _row.Name), kind) ?? "";
        }
        /// <summary>The kind the CAD program opens: the SolidWorks file when there is one, else the Fusion archive.</summary>
        string CadKind { get { return _row == null ? "" : _row.Files.Contains("cad") ? "cad" : _row.Files.Contains("f3d") ? "f3d" : ""; } }

        void Enable()
        {
            bool doc = _row != null, plain = Plain(_row), added = SelectedAdded != null;
            string kind = SelectedKind, look = LookKind;
            _open.Text = plain ? "Open file" : "Open in CAD";
            _open.Enabled = doc && (plain || CadKind != "");
            _view.Enabled = doc && (added || look == "dxf" || look == "pdf" || look == Vault.PlainKind || (look == "step" && StepViewer.Installed));
            _view.Text = added ? "Open the file" : look == "step" ? "View 3D model" : look == "pdf" ? "Open the PDF" : look == "dxf" ? "View flat pattern" : look == Vault.PlainKind ? "View a copy" : "View file";
            _folder.Enabled = doc && !added && WorkCopy(kind == "" ? CadKind : kind) != "";
            _take.Enabled = doc && _row.Owner == "" && _row.Access == "write";
            _release.Enabled = doc && _row.Mine;
            // a part or an assembly is checked in from its CAD program; a file of a folder here, by its owner
            _checkin.Enabled = plain && _row.Mine;
            // A file goes with the chosen part or assembly - anyone who may write in its project adds and removes such
            // files, the document is not taken for it - or, with a folder chosen, into the folder. A file of a folder is
            // a document: it is taken out of the vault as every document is, by an administrator.
            string to = AddsTo;
            _fileAdd.Enabled = to != null;
            _fileRemove.Enabled = added ? _row.Access == "write" : plain && _list.Admin && (_row.Owner == "" || _row.Mine);
            _fileHint.Text = _vault == null ? "" : to == null ? (_row == null && _folderPath == null ? "Choose a document or a folder: a file is added to it." : "You may only look here.")
                : to.StartsWith("d:") ? "Goes with: " + to.Substring(2) : "Goes into the folder: " + (to == "p:" ? "the vault, outside every project" : to.Substring(2));
            _noteAdd.Enabled = doc;
        }

        // ---------------- files of any kind, and notes ----------------
        /// <summary>Adds files of any kind to what is chosen in the tree. With a part or an assembly chosen they go
        /// with that document (a file of a name that is added already takes its place). With a folder chosen each
        /// becomes a document of the vault in that folder; there a file of a name that is in the vault already is
        /// replaced by its owner only, as its next revision.</summary>
        void AddFiles()
        {
            string to = AddsTo;
            if (to == null) return;
            bool withDocument = to.StartsWith("d:");
            string where = to.Substring(2);
            using (var pick = new OpenFileDialog { Title = "Add files to " + (where == "" ? "the vault" : where), Multiselect = true, CheckFileExists = true })
            {
                if (pick.ShowDialog(this) != DialogResult.OK || pick.FileNames.Length == 0) return;
                if (withDocument)
                {
                    var have = new HashSet<string>(_files.Items.Cast<ListViewItem>().Select(i => i.Tag as VaultAttachment).Where(a => a != null).Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
                    var again = pick.FileNames.Select(Path.GetFileName).Where(have.Contains).ToList();
                    if (again.Count > 0 && MessageBox.Show(this, "Already added - the new file takes its place:\n\n   " + string.Join("\n   ", again), Caption, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                }
                var said = new List<string>(); var refused = new List<string>();
                string last = null;
                foreach (var f in pick.FileNames)
                {
                    try
                    {
                        string done = "added";
                        if (withDocument) Vault.AddAttachment(_vault, Me, where, f); else done = Vault.AddFile(_vault, Me, where, f);
                        last = Path.GetFileName(f);
                        said.Add(last + (done == "added" ? "" : done == "updated" ? " (new revision)" : " (the same file is there already)"));
                    }
                    catch (VaultException ex) { refused.Add(ex.Message); }
                    catch (Exception ex) { refused.Add(Path.GetFileName(f) + ": " + ex.Message); }
                }
                if (refused.Count > 0) MessageBox.Show(this, string.Join("\n\n", refused), Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                // with a document the document stays chosen; in a folder the new file is chosen
                Reload(withDocument ? where : last);
                if (said.Count > 0) Say("Added " + (withDocument ? "to " + where : "into the folder") + ": " + string.Join(", ", said));
            }
        }
        /// <summary>A file added to a document is opened from a copy: the vault's own file is never handed to another program.</summary>
        void OpenAdded()
        {
            var added = SelectedAdded;
            if (_row == null || added == null) return;
            try
            {
                string path = AddedPath(added);
                if (path == "") throw new VaultException("The file is not in the vault any more. Press \"Refresh\".");
                string dir = Path.Combine(Path.GetTempPath(), "RouteFab-view");
                Directory.CreateDirectory(dir);
                string copy = Path.Combine(dir, Path.GetFileName(path));
                if (File.Exists(copy)) File.SetAttributes(copy, FileAttributes.Normal);
                File.Copy(path, copy, true);
                File.SetAttributes(copy, FileAttributes.ReadOnly);
                Process.Start(copy);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
        /// <summary>Takes the chosen file away. A file added to a document is deleted from the vault by anyone who may
        /// write there. A file of a folder is a document: an administrator takes it out, and nothing is destroyed -
        /// its folder, with every revision, goes to the vault's "deleted" folder.</summary>
        void RemoveFile()
        {
            var added = SelectedAdded;
            if (_row != null && added != null)
            {
                // a file added to a document: taken away by anyone who may write there
                if (_row.Access != "write") return;
                string file = added.Name, doc = _row.Name;
                if (MessageBox.Show(this, "Remove \"" + file + "\" from \"" + doc + "\"?\n\nThe file is deleted from the vault.", Caption, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                Guarded(() => { Vault.RemoveAttachment(_vault, Me, doc, file); Say("Removed " + file + "."); });
                return;
            }
            if (!Plain(_row) || !_list.Admin) return;
            string name = _row.Name;
            if (MessageBox.Show(this, "Take \"" + name + "\" out of the vault?\n\nIts revisions are kept in the vault's \"deleted\" folder.", Caption, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Guarded(() => { Vault.DeleteItem(_vault, Me, name); Say("\"" + name + "\" is taken out of the vault."); });
        }
        /// <summary>Checks in the owner's changed working copy of a plain file as its next revision and gives the file back.</summary>
        void CheckIn()
        {
            if (!Plain(_row) || !_row.Mine) return;
            string name = _row.Name;
            string state;
            Vault.WorkState(_vault, name, _workDir).TryGetValue(Vault.PlainKind, out state);
            if (state == "busy") { MessageBox.Show(this, "\"" + name + "\" is open in another program. Save and close it first.", Caption, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (state != "modified")
            {
                // nothing to put in: said, and the file may be given back as it is
                if (MessageBox.Show(this, "The copy of \"" + name + "\" in the working folder is not changed"
                    + (state == "none" || state == null ? " (there is no copy there: \"Open file\" makes one)" : "") + ".\n\nRelease the ownership without a new revision?", Caption, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                Guarded(() => { Vault.ReleaseOwnership(_vault, name, Me, false, _workDir); Say("\"" + name + "\" is released; no new revision."); });
                return;
            }
            string note = VaultUi.Ask(this, "Check in", "What was changed in " + name + ":", "", true);
            if (note == null) return;
            Guarded(() =>
            {
                var done = Vault.CheckinWork(_vault, name, _workDir, Me, note.Trim());
                Say(done.Value.Count == 0 ? "\"" + name + "\" was not changed; it is released." : "\"" + name + "\" is checked in as " + Vault.LabelAt(Vault.ReadItem(_vault, name), done.Key) + " and released.");
            });
        }
        void AddNote()
        {
            if (_row == null) return;
            string text = VaultUi.Ask(this, "Add a note", "A note on " + _row.Name + ":", "", true);
            if (string.IsNullOrWhiteSpace(text)) return;
            Guarded(() => { Vault.AddNote(_vault, Me, _row.Name, text); Say("The note is added."); });
        }
        /// <summary>The copy of that file in the working folder ("" = none there).</summary>
        string WorkCopy(string kind)
        {
            if (_row == null || kind == "" || _workDir == "") return "";
            var record = Vault.ReadItem(_vault, _row.Name);
            object files, f;
            if (record == null || !record.TryGetValue("files", out files) || Vault.D(files) == null || !Vault.D(files).TryGetValue(kind, out f)) return "";
            string path = Path.Combine(_workDir, Vault.S(Vault.D(f), "name"));
            return File.Exists(path) ? path : "";
        }

        // ---------------- looking ----------------
        /// <summary>The picture beside the file list: the flat pattern drawn here, the 3D model that can be turned with
        /// the mouse, or the picture Windows has for the file.</summary>
        void ShowPicture()
        {
            var old = _picture.Image;
            _picture.Image = null;
            if (old != null) old.Dispose();
            string kind = SelectedKind, look = LookKind, why = _row == null ? "" : "No picture for this file.";
            if (_row != null && look == "step" && StepViewer.Installed && StepViewer.Embedded && VaultPath(kind) != "")
            {
                if (_model == null) { _model = new StepViewBox { Dock = DockStyle.Fill }; _preview.Controls.Add(_model); }
                _picture.Visible = false; _noPicture.Visible = false;
                _model.Visible = true;
                _model.BringToFront();
                _model.ShowModel(VaultPath(kind), _row.Name);
                return;
            }
            if (_model != null) _model.Visible = false;
            try
            {
                if (_row != null && look == "dxf" && VaultPath(kind) != "")
                {
                    var d = DxfPreview.Read(VaultPath(kind));
                    if (!d.Empty) _picture.Image = DxfPreview.Render(d, Math.Max(60, _picture.Width), Math.Max(60, _picture.Height), Color.White, Color.FromArgb(30, 60, 110));
                    else why = "The flat pattern has nothing this window can draw.";
                }
                else
                {
                    // the picture Windows has for the file: of the document's own file, or of an added one
                    string path = SelectedAdded != null ? AddedPath(SelectedAdded) : VaultPath(kind);
                    var t = path == "" ? null : VaultUi.Thumbnail(path, Math.Max(64, Math.Min(256, Math.Min(_picture.Width, _picture.Height))));
                    if (t != null) _picture.Image = t;
                }
            }
            catch (Exception ex) { why = "The picture could not be made: " + ex.Message; }
            _noPicture.Text = why;
            _noPicture.Visible = _picture.Image == null;
            _picture.Visible = _picture.Image != null;
        }

        /// <summary>The chosen file, looked at large without the CAD program: a flat pattern and a 3D model in a window
        /// of the Connector (the model in the browser where Windows has no web view), a PDF by the program Windows
        /// opens PDF files with, any other plain file by the program Windows opens it with. The vault's own file is never
        /// handed to another program: such a file is opened from a read-only copy outside the working folder.</summary>
        void ViewFile()
        {
            if (SelectedAdded != null) { OpenAdded(); return; }
            string kind = LookKind, path = VaultPath(SelectedKind);
            if (_row == null || path == "") return;
            try
            {
                if (kind == "dxf") using (var f = new DxfViewForm(path, _row.Name)) f.ShowDialog(this);
                else if (kind == "step" && StepViewer.Installed)
                {
                    if (StepViewer.Embedded) using (var f = new StepViewForm(path, _row.Name)) f.ShowDialog(this);
                    else StepViewer.Open(path, _row.Name);
                }
                else if (kind == "pdf" || kind == Vault.PlainKind)
                {
                    string dir = Path.Combine(Path.GetTempPath(), "RouteFab-view");
                    Directory.CreateDirectory(dir);
                    string copy = Path.Combine(dir, Path.GetFileName(path));
                    if (File.Exists(copy)) File.SetAttributes(copy, FileAttributes.Normal);
                    File.Copy(path, copy, true);
                    File.SetAttributes(copy, FileAttributes.ReadOnly);
                    Process.Start(copy);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void ShowInFolder()
        {
            string path = WorkCopy(SelectedKind == "" ? CadKind : SelectedKind);
            if (path == "") return;
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }

        // ---------------- opening ----------------
        void Open() { if (Plain(_row)) OpenPlain(); else OpenInCad(); }

        /// <summary>Copies a plain file into the working folder under the vault's rules (read-only until it is yours)
        /// and hands it to the program Windows opens it with.</summary>
        void OpenPlain()
        {
            var row = _row;
            try
            {
                Directory.CreateDirectory(_workDir);
                var copy = Vault.Checkout(_vault, row.Name, _workDir, Me, new[] { Vault.PlainKind }).FirstOrDefault();
                if (copy == null || !File.Exists(copy.Path)) throw new VaultException("\"" + row.Name + "\" has no file in the vault.");
                try { Process.Start(copy.Path); }
                catch (System.ComponentModel.Win32Exception) { Process.Start("explorer.exe", "/select,\"" + copy.Path + "\""); }   // Windows has no program for it: shown in its folder
                string said = "Opened " + Path.GetFileName(copy.Path) + (row.Mine ? "" : "  (read-only: take ownership to change it)") + (copy.State == "kept" ? "  - the copy in the working folder was changed there and is kept" : "");
                Reload(row.Name);
                Say(said);
            }
            catch (VaultException ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        // ---------------- opening by the CAD program ----------------
        /// <summary>Copies the document and everything it is made of into the working folder under the vault's rules
        /// (read-only until it is yours) and hands the top file to the program Windows opens it with.</summary>
        void OpenInCad()
        {
            if (_row == null || CadKind == "") return;
            var row = _row;
            string kind = CadKind;
            try
            {
                Directory.CreateDirectory(_workDir);
                var all = new List<VaultRow>();
                Gather(row, all, new HashSet<string>());
                // a copy in the working folder that was changed there and is not this person's own work: asked once for all
                var keep = new List<string>(); var replace = new List<string>();
                var newer = new List<VaultNewer>();
                foreach (var r in all) newer.AddRange(Vault.NewerInWork(_vault, r.Name, _workDir, Me, new[] { "cad", "f3d", "drw" }));
                var asked = newer.Where(n => !n.Mine).ToList();
                if (asked.Count > 0)
                {
                    string names = string.Join("\n", asked.Take(12).Select(n => "   " + n.File + "   (saved " + n.WorkAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ", the vault's " + n.Label + ")"));
                    var answer = MessageBox.Show(this, "The working folder has files that were changed there after the vault's:\n\n" + names + (asked.Count > 12 ? "\n   ..." : "")
                        + "\n\nYes - keep them as they are.\nNo - put the vault's files over them.", Caption, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) return;
                    (answer == DialogResult.Yes ? keep : replace).AddRange(asked.Select(n => n.File));
                }
                string top = "";
                foreach (var r in all)
                {
                    var kinds = r.Files.Where(k => k == "cad" || k == "f3d" || k == "drw").ToList();
                    if (kinds.Count == 0) continue;
                    foreach (var c in Vault.Checkout(_vault, r.Name, _workDir, Me, kinds, null, keep, replace))
                        if (r.Key == row.Key && c.Kind == kind) top = c.Path;
                }
                if (top == "" || !File.Exists(top)) throw new VaultException("\"" + row.Name + "\" has no CAD file in the working folder.");
                Process.Start(top);
                Say("Opened " + Path.GetFileName(top) + (row.Mine ? "" : "  (read-only: take ownership to change it)"));
                Reload(row.Name);
            }
            catch (VaultException ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        void Gather(VaultRow r, List<VaultRow> all, HashSet<string> seen)
        {
            if (!seen.Add(r.Key)) return;
            all.Add(r);
            foreach (var c in r.Children)
            {
                VaultRow child;
                if (_byKey.TryGetValue(c.Key, out child)) Gather(child, all, seen);
            }
        }
    }

    /// <summary>A flat pattern in a window of its own: the drawing fitted to the window, with its size.</summary>
    public class DxfViewForm : Form
    {
        readonly DxfPreview.Drawing _drawing;
        readonly PictureBox _picture = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.White };
        public DxfViewForm(string path, string name)
        {
            _drawing = DxfPreview.Read(path);
            Text = name + "  -  " + Path.GetFileName(path);
            Width = 900; Height = 640;
            MinimumSize = new Size(360, 260);
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-dxf");
            Font = SystemFonts.MessageBoxFont;
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;
            var foot = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
            foot.Text = _drawing.Empty ? "Nothing to draw in this file."
                : "Size " + _drawing.Width.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " x " + _drawing.Height.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                    + "   " + _drawing.Drawn + " contours" + (_drawing.Skipped > 0 ? "   (" + _drawing.Skipped + " items of other kinds are not drawn)" : "");
            Controls.Add(_picture); Controls.Add(foot);
            _picture.SizeChanged += (o, e) => Draw();
            Shown += (o, e) => Draw();
        }
        void Draw()
        {
            var old = _picture.Image;
            _picture.Image = DxfPreview.Render(_drawing, Math.Max(60, _picture.Width), Math.Max(60, _picture.Height), Color.White, Color.FromArgb(30, 60, 110));
            if (old != null) old.Dispose();
        }
    }
}
