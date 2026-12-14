// The vault window: a panel in the SolidWorks task pane, made after the vault view of SolidWorks Workgroup PDM.
//
//   the tree      the vault, its PROJECTS (folders, as deep as you like), the documents of each project with their
//                 revision (1000-...SLDASM <A-02>), and under an assembly what it is made of
//   the preview   the picture of the picked document, any of its revisions
//   right click   Open, Document information, Check in, Take / Release ownership, Add note, Change project,
//                 Delete, Explain access, Options; on a project or the vault: New / Rename / Delete project
//   dragging      a document onto a project puts it there; a project onto a project (or the vault) moves it
//
// A document is OPENED as a copy in the working folder (the vault's own files are read-only and never edited),
// ownership is TAKEN (one owner at a time) and the owner CHECKS IN: the saved file becomes the next revision.
// What a person may see and do comes from the vault's administration (the Connector). The rules are in Vault.cs and
// VaultAdmin.cs; here is the window and what needs SolidWorks.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace RouteFab.SolidWorks
{
    public sealed class VaultPane : UserControl
    {
        readonly ISldWorks _sw;
        readonly Action _openSettings;
        readonly Label _head = new Label { AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Margin = new Padding(6, 6, 6, 2) };
        readonly TextBox _find = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(6, 2, 6, 2) };
        readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true, Margin = new Padding(6, 2, 6, 2), ImageList = VaultUi.Icons };
        readonly PictureBox _picture = new PictureBox { Width = 132, Height = 112, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(6, 2, 4, 2) };
        readonly ComboBox _revision = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Margin = new Padding(0, 2, 3, 2) };
        readonly Label _facts = new Label { AutoSize = true, MaximumSize = new Size(220, 0), Margin = new Padding(0, 2, 6, 2) };
        readonly Button _open = new Button { Text = "Open", AutoSize = true };
        readonly Button _take = new Button { Text = "Take ownership", AutoSize = true };
        readonly Button _release = new Button { Text = "Release ownership", AutoSize = true };
        readonly Button _checkin = new Button { Text = "Check in...", AutoSize = true };
        readonly Button _checkinActive = new Button { Text = "Check in active document...", AutoSize = true };
        readonly Button _newProject = new Button { Text = "New project...", AutoSize = true };
        readonly Label _say = new Label { AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(6, 4, 6, 6) };
        readonly ContextMenuStrip _menu = new ContextMenuStrip();
        readonly ToolTip _tips = new ToolTip();
        VaultList _list = new VaultList();
        Dictionary<string, VaultRow> _rows = new Dictionary<string, VaultRow>();
        /// <summary>The release of the SolidWorks running ("2016"), as it was when the list was last read; "" = not known.</summary>
        string _running = "";
        VaultRef _vault;
        string _picturePath = "";
        string _work = "";
        bool _filling;
        string _pickAfter;                 // what to pick once the tree is read again (a project that was just made)
        TreeNode _dropMark, _hover;        // the project a drag would land in; the row under the mouse
        Color _dropMarkBack, _dropMarkFore;
        int _hoverSince;
        // Several documents picked at once (Ctrl or Shift with a click, or several components picked in SolidWorks).
        // Empty = only the one row the tree itself has selected.
        readonly List<TreeNode> _marks = new List<TreeNode>();
        readonly Dictionary<TreeNode, Color[]> _markColors = new Dictionary<TreeNode, Color[]>();
        List<TreeNode> _before = new List<TreeNode>();   // what was picked when the mouse button went down
        TreeNode _anchor;                                // where a Shift-click range starts
        bool _keepMarks;
        SelectionWatch _watch;                           // tells this window what is picked in SolidWorks
        bool _followPending;
        readonly HashSet<string> _noPicture = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // documents (and file servers) SolidWorks gave no picture for
        static readonly TreeNode[] None = new TreeNode[0];

        public VaultPane(ISldWorks sw, Action openSettings)
        {
            _sw = sw;
            _openSettings = openSettings;
            Font = new Font("Segoe UI", 9f);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 6; i++) grid.RowStyles.Add(new RowStyle(i == 2 ? SizeType.Percent : SizeType.AutoSize, 100));
            var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            right.Controls.Add(new Label { Text = "Revision:", AutoSize = true, Margin = new Padding(0, 2, 3, 0) });
            right.Controls.Add(_revision);
            right.Controls.Add(_facts);
            var preview = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 0) };
            preview.Controls.Add(_picture); preview.Controls.Add(right);
            var acts = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(3, 0, 3, 0) };
            acts.Controls.AddRange(new Control[] { _open, _take, _release, _checkin, _checkinActive, _newProject });
            grid.Controls.Add(_head, 0, 0);
            grid.Controls.Add(_find, 0, 1);
            grid.Controls.Add(_tree, 0, 2);
            grid.Controls.Add(preview, 0, 3);
            grid.Controls.Add(acts, 0, 4);
            grid.Controls.Add(_say, 0, 5);
            Controls.Add(grid);
            _tips.SetToolTip(_find, "Find by number or name");
            _tips.SetToolTip(_open, "Copy the document to your working folder and open the copy");
            _tips.SetToolTip(_take, "The document becomes yours to change; others see your name on it");
            _tips.SetToolTip(_release, "Give the ownership back without a check-in");
            _tips.SetToolTip(_checkin, "Your saved changes of the picked document become its next revision");
            _tips.SetToolTip(_checkinActive, "Put the document open in SolidWorks - and what it is made of - into the vault");
            _tips.SetToolTip(_revision, "The revision the picture shows and Open opens. Take ownership offers to go back to it.");
            _tree.ContextMenuStrip = _menu;
            // One click picks one row, as in any tree. Ctrl + click adds a document to what is picked (or takes it out),
            // Shift + click picks every document from the last plain click to this one.
            _tree.MouseDown += (o, e) => { if (e.Button == MouseButtons.Left) _before = PickedNodes(); };
            _tree.AfterSelect += (o, e) =>
            {
                if (_filling || _keepMarks) return;
                // with Ctrl or Shift held the click itself decides (NodeMouseClick comes right after)
                if (e.Action == TreeViewAction.ByMouse && (ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
                _anchor = e.Node;
                SetMarks(None, null);
            };
            _tree.NodeMouseClick += (o, e) =>
            {
                if (e.Button == MouseButtons.Right) { if (!_marks.Contains(e.Node)) _tree.SelectedNode = e.Node; return; }   // a right-click on one of several picked rows keeps them all
                if (e.Button != MouseButtons.Left || _tree.HitTest(e.Location).Location == TreeViewHitTestLocations.PlusMinus) return;
                bool ctrl = (ModifierKeys & Keys.Control) != 0, shift = (ModifierKeys & Keys.Shift) != 0;
                if (ctrl || shift) ClickWith(e.Node, ctrl, shift, _before);
                else if (_marks.Count > 0) { _anchor = e.Node; SetMarks(None, e.Node); }
            };
            _tree.NodeMouseDoubleClick += (o, e) =>
            {
                if (e.Node == null || SelectedKey() == "" || e.Node.Nodes.Count > 0) return;
                if (DrawingPicked()) Do(OpenDrawing); else Do(() => OpenItem(false));
            };
            _menu.Opening += (o, e) => FillMenu();
            _find.TextChanged += (o, e) => FillTree();
            _revision.SelectedIndexChanged += (o, e) => { if (!_filling) ShowRevision(); };
            _open.Click += (o, e) => { if (DrawingPicked()) Do(OpenDrawing); else Do(() => OpenItem(false)); };
            _take.Click += (o, e) => Do(() => Take(false));
            _release.Click += (o, e) => Do(Release);
            _checkin.Click += (o, e) => Do(CheckInSelected);
            _checkinActive.Click += (o, e) => Do(() => CheckInActive(null));
            _newProject.Click += (o, e) => Do(() => NewProject(SelectedProject() ?? ""));
            _tips.SetToolTip(_newProject, "A new project (folder) in the picked project, or at the top of the vault");
            // Documents and projects are dragged onto a project, the way files are dragged in Explorer.
            _tree.ItemDrag += (o, e) => StartDrag(e);
            _tree.DragOver += (o, e) => DragOverTree(e);
            _tree.DragEnter += (o, e) => DragOverTree(e);
            _tree.DragLeave += (o, e) => Mark(null);
            _tree.DragDrop += (o, e) => DropOnTree(e);
            // Dropping needs the window to be registered with Windows; if that is refused the tree still works, and
            // "Change Project..." in the menu does the same thing.
            Action allowDrop = () => { try { if (!_tree.AllowDrop) _tree.AllowDrop = true; } catch (Exception ex) { Log.Write("vault window: dragging is off: " + ex.Message); } };
            if (_tree.IsHandleCreated) allowDrop(); else _tree.HandleCreated += (o, e) => allowDrop();
            Resize += (o, e) => { int w = Math.Max(160, ClientSize.Width - 16); _say.MaximumSize = new Size(w, 0); _facts.MaximumSize = new Size(Math.Max(80, w - _picture.Width - 12), 0); };
            Reload("");
            // What is picked in the SolidWorks tree (or on the model) is picked here too.
            if (_sw != null)
            {
                try { _watch = new SelectionWatch(_sw, FollowSoon); }
                catch (Exception ex) { Log.Write("vault window: the SolidWorks selection is not followed: " + ex.Message); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _watch != null) { try { _watch.Dispose(); } catch { } _watch = null; }
            if (disposing && _sealSoon != null) { _sealSoon.Dispose(); _sealSoon = null; }
            if (disposing && _yearSoon != null) { _yearSoon.Dispose(); _yearSoon = null; }
            base.Dispose(disposing);
        }

        // ---------------- several documents picked at once ----------------
        static bool IsDoc(TreeNode n) { return n != null && (n.Tag as string ?? "").StartsWith("d:"); }
        /// <summary>The rows that are picked now: the marked ones, or the one the tree has selected.</summary>
        internal List<TreeNode> PickedNodes()
        {
            if (_marks.Count > 0) return new List<TreeNode>(_marks);
            return _tree.SelectedNode == null ? new List<TreeNode>() : new List<TreeNode> { _tree.SelectedNode };
        }
        /// <summary>The documents that are picked, each once (the row of a drawing stands for its document).</summary>
        internal List<VaultRow> Picked()
        {
            var result = new List<VaultRow>();
            foreach (var n in PickedNodes())
            {
                string t = n.Tag as string ?? "";
                VaultRow r;
                if ((t.StartsWith("d:") || t.StartsWith("w:")) && _rows.TryGetValue(t.Substring(2), out r) && !result.Contains(r)) result.Add(r);
            }
            return result;
        }

        /// <summary>Marks these document rows as picked together (two or more; fewer = no marks) and makes
        /// <paramref name="primary"/> the row the tree itself has selected.</summary>
        internal void SetMarks(IList<TreeNode> nodes, TreeNode primary)
        {
            foreach (var kv in _markColors)
            {
                try { if (kv.Key.TreeView != null) { kv.Key.BackColor = kv.Value[0]; kv.Key.ForeColor = kv.Value[1]; } } catch { }
            }
            _markColors.Clear();
            _marks.Clear();
            var docs = nodes.Where(IsDoc).Distinct().ToList();
            if (docs.Count > 1)
            {
                foreach (var n in docs)
                {
                    _markColors[n] = new[] { n.BackColor, n.ForeColor };
                    n.BackColor = SystemColors.Highlight; n.ForeColor = SystemColors.HighlightText;
                    _marks.Add(n);
                }
            }
            if (primary != null && _tree.SelectedNode != primary)
            {
                _keepMarks = true;
                try { _tree.SelectedNode = primary; } finally { _keepMarks = false; }
            }
            ShowSelected();
        }

        /// <summary>What a click with Ctrl or Shift does; <paramref name="before"/> = the rows picked before it.</summary>
        internal void ClickWith(TreeNode n, bool ctrl, bool shift, IList<TreeNode> before)
        {
            if (!IsDoc(n)) { _anchor = n; SetMarks(None, n); return; }   // projects and drawings are picked one at a time
            var now = new List<TreeNode>();
            if (shift && _anchor != null && _anchor.TreeView == _tree)
            {
                // every document row from the anchor to the click, in the order the tree shows them
                TreeNode from = _anchor, to = n;
                bool forward = false;
                for (var x = from; x != null; x = x.NextVisibleNode) if (x == to) { forward = true; break; }
                if (!forward) { from = n; to = _anchor; }
                for (var x = from; x != null; x = x.NextVisibleNode) { if (IsDoc(x)) now.Add(x); if (x == to) break; }
            }
            else
            {
                now.AddRange(before.Where(IsDoc));
                if (now.Contains(n)) now.Remove(n); else now.Add(n);
                _anchor = n;
            }
            SetMarks(now, now.Contains(n) ? n : now.LastOrDefault() ?? n);
        }

        // ---------------- what is picked in SolidWorks is picked here ----------------
        /// <summary>A library part lives in the SolidWorks library folder: one file there holds every size.</summary>
        internal static bool IsLibraryPath(string path) { return Regex.IsMatch(path ?? "", @"[\\/]solidworks data[^\\/]*[\\/]browser[\\/]", RegexOptions.IgnoreCase); }
        /// <summary>The name the vault knows a component by: a library part by its configuration (the size), anything
        /// else by its file name.</summary>
        internal static string VaultNameOf(string path, string configuration)
        {
            if (string.IsNullOrEmpty(path)) return "";
            return IsLibraryPath(path) ? (configuration ?? "").Trim() : Path.GetFileNameWithoutExtension(path);
        }

        /// <summary>The row of a document where it sits in its project (the same document is also shown inside every
        /// assembly that uses it).</summary>
        TreeNode HomeNode(string key)
        {
            TreeNode any = null;
            var todo = new Stack<TreeNode>(_tree.Nodes.Cast<TreeNode>());
            while (todo.Count > 0)
            {
                var n = todo.Pop();
                if ((n.Tag as string) == "d:" + key)
                {
                    string parent = n.Parent == null ? "" : n.Parent.Tag as string ?? "";
                    if (parent.StartsWith("p:") || parent == "v:") return n;
                    any = any ?? n;
                }
                foreach (TreeNode c in n.Nodes) todo.Push(c);
            }
            return any;
        }

        /// <summary>Picks these documents in the tree (one = an ordinary selection, more = all of them marked) and
        /// scrolls to the last one. Names the vault does not hold are passed over. Answers how many were found.</summary>
        internal int PickDocuments(IList<string> names)
        {
            if (_vault == null) return 0;
            var nodes = new List<TreeNode>();
            foreach (var name in names)
            {
                var n = HomeNode(Vault.KeyOf(name));
                if (n != null && !nodes.Contains(n)) nodes.Add(n);
            }
            if (nodes.Count == 0) return 0;
            var last = nodes[nodes.Count - 1];
            last.EnsureVisible();
            _anchor = last;
            SetMarks(nodes.Count > 1 ? (IList<TreeNode>)nodes : None, last);
            return nodes.Count;
        }

        /// <summary>SolidWorks said its selection changed. The reading is done a moment later, in this window's own
        /// turn: several notices in a row cost one reading, and nothing is asked of SolidWorks in the middle of its notice.</summary>
        void FollowSoon()
        {
            if (_followPending || !IsHandleCreated || IsDisposed) return;
            _followPending = true;
            try { BeginInvoke((Action)Follow); } catch { _followPending = false; }
        }
        void Follow()
        {
            _followPending = false;
            try
            {
                var model = _sw.ActiveDoc as IModelDoc2;
                var picks = model == null || _vault == null ? null : model.SelectionManager as ISelectionMgr;
                if (picks == null) return;
                int count = Math.Min(picks.GetSelectedObjectCount2(-1), 300);
                var names = new List<string>();
                for (int i = 1; i <= count; i++)
                {
                    // the component a picked face, edge, feature or tree row belongs to
                    var c = picks.GetSelectedObjectsComponent4(i, -1) as IComponent2;
                    string name = c == null ? "" : VaultNameOf(c.GetPathName(), c.ReferencedConfiguration);
                    if (name != "" && !names.Contains(name)) names.Add(name);
                }
                if (names.Count > 0) PickDocuments(names);   // nothing of a component picked: the tree stays as it is
            }
            catch (Exception ex) { Log.Write("vault window: reading the SolidWorks selection failed: " + ex.Message); }
        }

        // ---------------- where things are ----------------
        static string User { get { return System.Environment.UserName; } }
        /// <summary>For the window check (test/VaultPaneCheck.cs): a vault and a working folder other than the settings'.</summary>
        internal static string CheckVaultDir, CheckWorkDir;
        internal static string WorkDir(Settings s)
        {
            if (CheckWorkDir != null) return CheckWorkDir;
            string w = (s.PDM_WORKDIR ?? "").Trim();
            return w != "" ? w : VaultUi.DefaultWorkDir;
        }
        static VaultRef OpenVault(Settings s)
        {
            if (CheckVaultDir != null) return Vault.Open(CheckVaultDir);
            if ((s.PDM_VAULT ?? "").Trim() == "") throw new VaultException("No vault folder is set. Right-click here and choose Options to say where the vault is.");
            return Vault.Open(s.PDM_VAULT);
        }
        IWin32Window Owner { get { return new HwndOwner(Attention.MainWindowOf(_sw)); } }

        // ---------------- the tree ----------------
        /// <summary>Reads the vault again and shows it; <paramref name="message"/> goes to the line at the bottom.</summary>
        public void Reload(string message, bool bad = false)
        {
            string picked = _pickAfter ?? SelectedTag();
            _pickAfter = null;
            try
            {
                var s = Settings.Load();
                _vault = OpenVault(s);
                _work = WorkDir(s);
                _list = Vault.List(_vault, _work, User);
                _rows = _list.Items.ToDictionary(r => r.Key, r => r);
                _running = RunningYear();
                if (!_sealedOnce) { _sealedOnce = true; Seal(true); }
                _head.Text = (_list.Name == "" ? "Vault" : _list.Name) + "  (" + System.Environment.MachineName.ToLowerInvariant() + " / " + User + ")";
                _tips.SetToolTip(_head, _vault.Dir + "\nWorking folder: " + WorkDir(s) + (_list.Admin ? "\nYou administer this vault." : ""));
                if (message == "" && _list.Items.Count == 0 && !_list.Admin)
                {
                    var why = Vault.AccessOf(_vault, User, "");
                    if (!why.CanRead) { message = "Nothing in this vault is open to you: " + why.Why + "."; bad = true; }
                }
            }
            catch (VaultException ex)
            {
                _vault = null;
                _list = new VaultList();
                _rows = new Dictionary<string, VaultRow>();
                _head.Text = "Vault";
                if (message == "") { message = ex.Message; bad = true; }
            }
            catch (Exception ex)
            {
                Log.Write("vault window: reading the vault failed: " + ex);
                if (message == "") { message = "The vault could not be read: " + ex.Message; bad = true; }
            }
            LearnYears();
            FillTree(picked);
            Say(message, bad);
        }

        // The release of files the vault was not told about (checked in by a tool that could not ask): SolidWorks is
        // asked about each file once, a few at a time, so a big vault does not hold the window up. What is found to
        // be newer than this SolidWorks is then said in the tree. Nothing is written to the vault.
        readonly Queue<VaultRow> _yearTodo = new Queue<VaultRow>();
        readonly List<string> _yearNewer = new List<string>();
        int _yearAsked;
        Timer _yearSoon;
        void LearnYears()
        {
            _yearTodo.Clear();
            if (_sw == null || _running == "") return;
            foreach (var r in _rows.Values)
            {
                if (r.CadPath == "" || r.CadYear != "") continue;
                string year;
                if (_formatSeen.TryGetValue(r.CadPath, out year)) r.CadYear = year; else _yearTodo.Enqueue(r);
            }
            if (_yearTodo.Count == 0) return;
            if (_yearSoon == null) { _yearSoon = new Timer { Interval = 40 }; _yearSoon.Tick += (o, e) => LearnSomeYears(); }
            _yearSoon.Start();
        }
        void LearnSomeYears()
        {
            try
            {
                var until = DateTime.UtcNow.AddMilliseconds(30);
                var told = new List<VaultRow>();
                bool pickedOne = false;
                var picked = Picked().Count > 1 ? null : Selected();
                while (_yearTodo.Count > 0 && DateTime.UtcNow < until)
                {
                    var r = _yearTodo.Dequeue();
                    string year;
                    if (!_formatSeen.TryGetValue(r.CadPath, out year)) { _formatSeen[r.CadPath] = year = SavedIn(r.CadPath, false); _yearAsked++; }
                    r.CadYear = year;
                    if (SwFileVersion.RowNote(year, _running) != "") { told.Add(r); _yearNewer.Add(r.Name + " (" + year + ")"); }
                    if (r == picked) pickedOne = true;
                }
                if (told.Count > 0) MarkNewer(told);
                if (pickedOne) ShowRevision();
                if (_yearTodo.Count > 0) return;
                _yearSoon.Stop();
                if (_yearAsked > 0) Log.Write("vault window: the vault was not told the release of " + _yearAsked + " file(s): SolidWorks was asked; newer than this SolidWorks " + _running + ": " + (_yearNewer.Count == 0 ? "none" : string.Join(", ", _yearNewer)));
                _yearAsked = 0;
                _yearNewer.Clear();
            }
            catch (Exception ex)
            {
                _yearTodo.Clear();
                if (_yearSoon != null) _yearSoon.Stop();
                Log.Write("vault window: asking SolidWorks about the release of the vault's files stopped: " + ex.Message);
            }
        }
        /// <summary>Says in the tree, at every place a document is shown, that it is saved in a newer SolidWorks.</summary>
        void MarkNewer(List<VaultRow> rows)
        {
            var notes = rows.ToDictionary(r => "d:" + r.Key, r => SwFileVersion.RowNote(r.CadYear, _running));
            var todo = new Stack<TreeNode>(_tree.Nodes.Cast<TreeNode>());
            while (todo.Count > 0)
            {
                var n = todo.Pop();
                foreach (TreeNode c in n.Nodes) todo.Push(c);
                string note;
                if (!notes.TryGetValue(n.Tag as string ?? "", out note) || note == "" || n.Text.EndsWith("[" + note + "]")) continue;
                n.Text += "   [" + note + "]";
                n.ToolTipText += "\n" + note + ": Open shows its last revision for this SolidWorks, Take ownership goes back to it.";
            }
        }

        void Say(string text, bool bad)
        {
            _say.ForeColor = bad ? Color.Firebrick : SystemColors.ControlText;
            _say.Text = text ?? "";
        }

        string SelectedTag() { return _tree.SelectedNode == null ? "" : _tree.SelectedNode.Tag as string ?? ""; }
        /// <summary>The picked document; the row of its drawing ("w:") stands for the same document.</summary>
        string SelectedKey() { string t = SelectedTag(); return t.StartsWith("d:") || t.StartsWith("w:") ? t.Substring(2) : ""; }
        bool DrawingPicked() { return SelectedTag().StartsWith("w:"); }
        VaultRow Selected() { VaultRow r; return _rows.TryGetValue(SelectedKey(), out r) ? r : null; }
        /// <summary>The picked project, or the project of the picked document; null when the vault itself is picked.</summary>
        string SelectedProject()
        {
            string t = SelectedTag();
            if (t.StartsWith("p:")) return t.Substring(2);
            var r = Selected();
            return r == null ? null : r.Project;
        }

        static string RowText(VaultRow r, double qty, string running = "")
        {
            string t = (r.CadFile != "" ? r.CadFile : r.Name) + " <" + r.Label + ">";
            if (qty > 0) t += "   x" + qty.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (r.Owner != "") t += r.Mine ? "   [yours]" : "   [" + r.Owner + "]";
            if (r.Work == "modified") t += "   changed here";
            else if (r.Work == "outdated") t += "   old copy here";
            else if (r.Work == "busy") t += "   in use";
            // saved in a newer SolidWorks than the one running: said in the tree, with the release
            string newer = SwFileVersion.RowNote(r.CadYear, running);
            if (newer != "") t += "   [" + newer + "]";
            return t;
        }

        TreeNode NodeOf(string key, double qty, HashSet<string> trail)
        {
            VaultRow r;
            if (!_rows.TryGetValue(key, out r)) return new TreeNode(key + "   (not in the vault, or not open to you)") { ForeColor = SystemColors.GrayText, ImageKey = "none", SelectedImageKey = "none" };
            string icon = VaultUi.IconOf(r);
            string newer = SwFileVersion.RowNote(r.CadYear, _running);
            var n = new TreeNode(RowText(r, qty, _running)) { Tag = "d:" + key, ToolTipText = r.Name + (r.Description == "" ? "" : "\n" + r.Description) + (newer == "" ? "" : "\n" + newer + ": Open shows its last revision for this SolidWorks, Take ownership goes back to it."), ImageKey = icon, SelectedImageKey = icon };
            if (r.Access != "write") n.ForeColor = SystemColors.GrayText;   // yours only to look at
            // the drawing of the document is its first row, with the revision the drawing itself was last changed in
            if (r.DrwFile != "")
                n.Nodes.Add(new TreeNode(r.DrwFile + " <" + r.DrwLabel + ">") { Tag = "w:" + key, ToolTipText = "The drawing of " + r.Name + ". Double-click opens it.", ImageKey = "drw", SelectedImageKey = "drw", ForeColor = n.ForeColor });
            if (trail.Add(key))
            {
                foreach (var c in r.Children) n.Nodes.Add(NodeOf(c.Key, c.Value, trail));
                trail.Remove(key);
            }
            return n;
        }

        static void Expanded(TreeNodeCollection nodes, HashSet<string> into)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.IsExpanded && n.Tag is string) into.Add((string)n.Tag);
                Expanded(n.Nodes, into);
            }
        }
        static void Expand(TreeNodeCollection nodes, HashSet<string> tags)
        {
            foreach (TreeNode n in nodes)
            {
                // only folders are opened again: the same assembly can sit in several places of the tree
                if (n.Tag is string && tags.Contains((string)n.Tag) && ((string)n.Tag).StartsWith("p:")) n.Expand();
                Expand(n.Nodes, tags);
            }
        }

        void FillTree(string pick = null)
        {
            pick = pick ?? SelectedTag();
            var open = new HashSet<string>();
            Expanded(_tree.Nodes, open);
            _filling = true;
            _tree.BeginUpdate();
            _marks.Clear(); _markColors.Clear(); _anchor = null;   // the rows are made anew: what was marked is gone with them
            _tree.Nodes.Clear();
            if (_vault != null)
            {
                var root = new TreeNode(_head.Text) { Tag = "v:", ImageKey = "vault", SelectedImageKey = "vault" };
                _tree.Nodes.Add(root);
                string q = _find.Text.Trim().ToLowerInvariant();
                if (q != "")
                {
                    foreach (var r in _list.Items.Where(i => (i.Name + " " + i.Number + " " + i.Description + " " + i.Project).ToLowerInvariant().Contains(q)).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                        root.Nodes.Add(NodeOf(r.Key, 0, new HashSet<string> { r.Key }));   // a flat list: the document without what is inside
                }
                else
                {
                    var made = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
                    VaultUi.FillProjects(root.Nodes, _list.Projects, made);
                    TreeNode loose = null;
                    foreach (var r in _list.Items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        TreeNode home;
                        if (r.Project == "" || !made.TryGetValue(r.Project, out home))
                        {
                            if (loose == null) loose = new TreeNode(VaultUi.NoProject) { Tag = "p:", ImageKey = "folder", SelectedImageKey = "folder", ForeColor = SystemColors.GrayText };
                            home = loose;
                        }
                        home.Nodes.Add(NodeOf(r.Key, 0, new HashSet<string>()));
                    }
                    if (loose != null) root.Nodes.Add(loose);
                }
                root.Expand();
                // the first time the top projects are open; after that the tree stays the way the person left it
                if (q == "" && open.Count == 0) { foreach (TreeNode n in root.Nodes) if (n.Tag is string && ((string)n.Tag).StartsWith("p:")) n.Expand(); }
                else Expand(root.Nodes, open);
            }
            _tree.EndUpdate();
            _filling = false;
            if (pick != "") { var again = Find(_tree.Nodes, pick); if (again != null) { _filling = true; _tree.SelectedNode = again; _filling = false; } }
            ShowSelected();
        }
        static TreeNode Find(TreeNodeCollection nodes, string tag)
        {
            foreach (TreeNode n in nodes)
            {
                if ((n.Tag as string) == tag) return n;
                var deeper = Find(n.Nodes, tag);
                if (deeper != null) return deeper;
            }
            return null;
        }

        static readonly Dictionary<string, string> KindText = new Dictionary<string, string>
            { { "assembly", "assembly" }, { "sheet", "sheet part" }, { "profile", "profile" }, { "purchased", "purchased" }, { "machined", "machined" }, { "other", "part" } };

        // ---------------- the picked document: buttons, facts, the picture ----------------
        void ShowSelected()
        {
            var many = Picked();
            if (many.Count > 1)
            {
                // several documents: only what can be done to all of them at once
                _open.Enabled = false;
                _take.Visible = many.Any(m => m.Owner == "" && m.Access == "write");
                _release.Visible = many.Any(m => m.Mine);
                _checkin.Visible = false;
                _newProject.Visible = false;
                _filling = true;
                _revision.Items.Clear();
                _revision.Enabled = false;
                _filling = false;
                var where = many.Select(m => m.Project == "" ? VaultUi.NoProject : m.Project).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _facts.Text = many.Count + " documents picked\n" + (where.Count == 1 ? "all in " + where[0] : "in " + where.Count + " projects") + "\nright-click for what can be done with all of them";
                ShowPicture();
                return;
            }
            var r = Selected();
            _open.Enabled = r != null && (r.CadFile != "" || r.Files.Contains("step") || r.Kind == Vault.PlainKind);
            _take.Visible = r != null && r.Owner == "" && r.Access == "write";
            _release.Visible = r != null && r.Mine;
            _checkin.Visible = r != null && r.Mine;
            _newProject.Visible = r == null && _vault != null && Vault.CanManageIn(_vault, User, SelectedProject() ?? "");
            _filling = true;
            _revision.Items.Clear();
            if (r != null) foreach (var rev in r.Revisions) _revision.Items.Add(rev.Value + (rev.Key == r.Rev ? "  (latest)" : ""));
            if (_revision.Items.Count > 0)
            {
                int held = HeldRevision(r);
                int at = held == 0 ? -1 : r.Revisions.FindIndex(x => x.Key == held);
                _revision.SelectedIndex = at >= 0 ? at : 0;
            }
            _revision.Enabled = _revision.Items.Count > 1;
            _filling = false;
            if (r == null)
            {
                string p = SelectedProject();
                _facts.Text = _vault == null ? "" : p == null ? _list.Items.Count + " documents, " + _list.Projects.Count + " projects" : p == "" ? "Documents that are in no project" : "Project " + p;
            }
            else
            {
                ShowFacts(r);
            }
            ShowPicture();
            if (r != null && _picturePath == "" && r.CadFile == "" && r.DrwFile == "") _facts.Text += "\nno picture: the vault has no SolidWorks file of it";
        }

        /// <summary>The description of the picked document. The line about the SolidWorks release is about the
        /// revision picked in the box.</summary>
        void ShowFacts(VaultRow r)
        {
            var facts = new List<string> { KindText.ContainsKey(r.Kind) ? KindText[r.Kind] : r.Kind };
            if (r.Description != "") facts.Add(r.Description);
            facts.Add(r.Mine ? "you own it" : r.Owner != "" ? "owned by " + r.Owner : r.Access == "write" ? "nobody owns it" : "read only for you");
            if (r.Work == "modified") facts.Add("your copy is changed");
            int heldRev = r.CadFile == "" ? 0 : Vault.OlderCopyRevision(_work, r.CadFile);
            int hereRev = heldRev > 0 ? 0 : HeldRevision(r);
            if (heldRev > 0 && heldRev < r.Rev) facts.Add("the working folder holds " + LabelOf(r, heldRev) + ", opened on purpose: Check in makes it the newest revision again");
            else if (hereRev > 0) facts.Add("the working folder holds " + LabelOf(r, hereRev) + ": the last revision SolidWorks " + _running + " can open");
            else if (r.Work == "outdated") facts.Add("your copy is older than the vault");
            string saved = SavedInFact(r);
            if (saved != "") facts.Add(saved);
            if (r.Notes.Count > 0) facts.Add(r.Notes.Count + (r.Notes.Count == 1 ? " note" : " notes"));
            _facts.Text = string.Join("\n", facts);
        }

        /// <summary>Another revision was picked in the box: the description and the picture follow.</summary>
        void ShowRevision()
        {
            var r = Picked().Count > 1 ? null : Selected();
            if (r != null) ShowFacts(r);
            ShowPicture();
            if (r != null && _picturePath == "" && r.CadFile == "" && r.DrwFile == "") _facts.Text += "\nno picture: the vault has no SolidWorks file of it";
        }

        /// <summary>The older revision the working folder holds of a document, when that is what the person sees
        /// here: they opened it on purpose, or the newest one is saved in a newer SolidWorks than this one and the
        /// last revision this SolidWorks can open came instead. 0 = the newest - also for a copy that is simply out of
        /// date: the open brings the newest one.</summary>
        int HeldRevision(VaultRow r)
        {
            if (r == null || r.CadFile == "" || _vault == null) return 0;
            int chosen = Vault.OlderCopyRevision(_work, r.CadFile);
            if (chosen > 0) return chosen < r.Rev ? chosen : 0;
            if (_running == "" || r.Work == "current" || r.Work == "none") return 0;
            try
            {
                var record = Vault.ReadItem(_vault, r.Name);
                if (record == null || !SwFileVersion.IsNewer(YearAt(_vault, record, Vault.I(record, "rev")), _running)) return 0;
                int rev = Vault.WorkRevision(_work, r.CadFile);
                return rev > 0 && rev < r.Rev && rev == RevisionHere(_vault, record, _running) ? rev : 0;
            }
            catch (VaultException) { return 0; }
        }

        /// <summary>The revision picked in the box; the newest one when nothing is picked there.</summary>
        int PickedRevision(VaultRow r)
        {
            if (r == null) return 0;
            return _revision.SelectedIndex >= 0 && _revision.SelectedIndex < r.Revisions.Count ? r.Revisions[_revision.SelectedIndex].Key : r.Rev;
        }

        void ShowPicture()
        {
            string path = "";
            var r = Picked().Count > 1 ? null : Selected();
            try
            {
                if (r != null && _vault != null && _revision.SelectedIndex >= 0 && _revision.SelectedIndex < r.Revisions.Count)
                {
                    var record = Vault.ReadItem(_vault, r.Name);
                    int rev = r.Revisions[_revision.SelectedIndex].Key;
                    // the picture of what is picked: the drawing's own when its row is picked; a document with no
                    // SolidWorks file in the vault (a library part) shows the picture saved beside its revisions
                    path = Vault.PictureFile(_vault, record, rev, DrawingPicked());
                    if (path == "") path = MakePreview(record);
                }
            }
            catch { path = ""; }
            if (path == _picturePath) return;
            _picturePath = path;
            var old = _picture.Image;
            _picture.Image = path == "" ? null : VaultUi.Thumbnail(path, 256);
            if (old != null) old.Dispose();
        }

        /// <summary>A library part (a screw, a nut, a washer) keeps no SolidWorks file in the vault: one library file
        /// holds every size. Windows therefore has no picture of it - but SolidWorks keeps one for each size inside the
        /// library file. That picture is copied into the vault once (preview.png beside the revisions) and shown from
        /// there ever after, also on a computer that does not have the library. "" = no picture could be had.</summary>
        string MakePreview(Dictionary<string, object> record)
        {
            if (_sw == null || _vault == null || record == null) return "";
            string name = Vault.S(record, "name");
            var source = record.ContainsKey("source") ? Vault.D(record["source"]) : null;
            string file = Vault.S(source, "path"), config = Vault.S(source, "config");
            if (config == "") config = Vault.S(Vault.D(record["item"]), "config");
            if (file == "" || _noPicture.Contains(name)) return "";
            // a library on another computer that is switched off must not hold SolidWorks up at every click
            string server = file.StartsWith(@"\\") ? string.Join(@"\", file.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Take(2)) : "";
            if (server != "" && _noPicture.Contains(@"\\" + server)) return "";
            string bmp = Path.Combine(Path.GetTempPath(), "routefab-preview-" + Guid.NewGuid().ToString("N") + ".bmp");
            try
            {
                var look = System.Threading.Tasks.Task.Factory.StartNew(() => File.Exists(file));
                if (!look.Wait(2500))
                {
                    if (server != "") _noPicture.Add(@"\\" + server);
                    Log.Write("vault window: no picture for " + name + ": " + file + " did not answer in time");
                    return "";
                }
                Bitmap picture = null;
                string how = "";
                if (look.Result)
                {
                    try
                    {
                        if (_sw.GetPreviewBitmapFile(file, config, bmp) && File.Exists(bmp))
                        {
                            using (var read = new Bitmap(bmp)) picture = new Bitmap(read);
                            how = "the picture SolidWorks keeps for the configuration \"" + config + "\"";
                        }
                    }
                    catch (Exception ex) { Log.Write("vault window: GetPreviewBitmapFile for " + name + ": " + ex.Message); }
                    if (picture == null)
                    {
                        // the picture of the library file as a whole: the same part, perhaps another size of it
                        picture = VaultUi.Thumbnail(file, 256);
                        how = "the picture of the library file itself (SolidWorks had none for the configuration)";
                    }
                }
                if (picture == null)
                {
                    _noPicture.Add(name);
                    Log.Write("vault window: no picture for " + name + ": " + (look.Result ? "neither SolidWorks nor Windows has one for " : "not found: ") + file);
                    return "";
                }
                string to = Vault.PreviewPath(_vault, name);
                using (picture)
                {
                    picture.Save(to + ".tmp", System.Drawing.Imaging.ImageFormat.Png);
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(to + ".tmp", to);
                }
                Log.Write("vault window: picture of " + name + " saved in the vault - " + how);
                return to;
            }
            catch (Exception ex)
            {
                _noPicture.Add(name);
                Log.Write("vault window: no picture for " + name + ": " + ex.Message);
                return "";
            }
            finally { try { if (File.Exists(bmp)) File.Delete(bmp); } catch { } }
        }

        // ---------------- the right-click menu ----------------
        void Item(string text, Func<string> action, bool enabled = true)
        {
            var item = new ToolStripMenuItem(text) { Enabled = enabled };
            item.Click += (o, e) => Do(action);
            _menu.Items.Add(item);
        }
        void Line() { if (_menu.Items.Count > 0 && !(_menu.Items[_menu.Items.Count - 1] is ToolStripSeparator)) _menu.Items.Add(new ToolStripSeparator()); }

        void FillMenu()
        {
            _menu.Items.Clear();
            var many = Picked();
            if (_vault != null && many.Count > 1)
            {
                // several documents are picked: what is done to all of them in one go
                _menu.Items.Add(new ToolStripMenuItem(many.Count + " documents picked") { Enabled = false });
                Line();
                Item("Change Project...", ChangeProject, many.Any(m => m.Access == "write" && (m.Owner == "" || m.Mine)));
                Line();
                Item("Take Ownership", () => Take(false), many.Any(m => m.Owner == "" && m.Access == "write"));
                Item("Release Ownership", Release, many.Any(m => m.Mine));
                Line();
                Item("Delete...", Delete, _list.Admin);
                Line();
                TailOfMenu();
                return;
            }
            var r = Selected();
            string project = SelectedProject();
            if (_vault != null && r == null)
            {
                // the vault itself, a project, or "no project" is picked: what is done with projects
                string parent = project ?? "";
                bool real = parent != "";
                Item(real ? "New Project Inside..." : "New Project...", () => NewProject(parent), Vault.CanManageIn(_vault, User, parent));
                if (real)
                {
                    bool manages = Vault.CanManageIn(_vault, User, Vault.ParentProject(parent));
                    Item("Rename Project...", RenameProject, manages);
                    Item("Delete Project", DeleteProject, manages);
                }
                Line();
            }
            if (r != null)
            {
                bool canOpen = r.CadFile != "" || r.Files.Contains("step");
                if (DrawingPicked()) Item("Open Drawing", OpenDrawing);
                Item(DrawingPicked() ? "Open the Model / Check Out Document" : "Open / Check Out Document", () => OpenItem(false), canOpen);
                Item("Open and Take Ownership", () => OpenItem(true), canOpen && r.CadFile != "" && (r.Mine || (r.Owner == "" && r.Access == "write")));
                if (r.DrwFile != "" && !DrawingPicked()) Item("Open Drawing", OpenDrawing);
                Item("Document Information...", Info);
                Line();
                Item("Check in...", CheckInSelected, r.Mine);
            }
            if (_vault != null)
            {
                Item(project != null && r == null ? "Check in Active Document Here..." : "Check in Active Document...", () => CheckInActive(r == null ? project : null));
                Line();
            }
            if (r != null)
            {
                Item("Take Ownership", () => Take(false), r.Owner == "" && r.Access == "write");
                if (r.Children.Count > 0) Item("Take Ownership with Everything Inside", () => Take(true), r.Access == "write" && (r.Owner == "" || r.Mine));
                Item("Release Ownership", Release, r.Mine || (r.Owner != "" && _list.Admin));
                Line();
                Item("Add Note...", AddNote);
                Item("Change Project...", ChangeProject, r.Access == "write" && (r.Owner == "" || r.Mine));
                Item("Delete...", Delete, _list.Admin);
            }
            if (_vault != null && (r != null || project != null)) Item("Explain Access...", ExplainAccess);
            Line();
            TailOfMenu();
        }

        /// <summary>The end of every menu: finding, reading the vault again, the settings.</summary>
        void TailOfMenu()
        {
            var find = new ToolStripMenuItem("Find / Search");
            find.Click += (o, e) => { _find.Focus(); _find.SelectAll(); };
            _menu.Items.Add(find);
            var refresh = new ToolStripMenuItem("Refresh Vault View");
            refresh.Click += (o, e) => { Reload(""); Seal(true); };
            _menu.Items.Add(refresh);
            var options = new ToolStripMenuItem("Options...");
            options.Click += (o, e) => { if (VaultUi.EditFolders(Owner)) Reload("The vault folders are saved."); };
            _menu.Items.Add(options);
            if (_openSettings != null)
            {
                var all = new ToolStripMenuItem("All Settings...");
                all.Click += (o, e) => { _openSettings(); Reload(""); };
                _menu.Items.Add(all);
            }
        }

        // ---------------- what the commands do ----------------
        /// <summary>Runs one action; whatever happens, the list is read again, so the window never shows an old state.
        /// A null answer means "nothing was done" (a dialog was cancelled): the line at the bottom stays.</summary>
        // The read-only mark of the vault's revision files: put back once when the window is first filled, on "Refresh
        // Vault View", and a few seconds after anything was done here (a sync program drops it from new files).
        bool _sealedOnce;
        Timer _sealSoon;
        void Seal(bool all)
        {
            if (_vault == null) return;
            try
            {
                int marked = Vault.Seal(_vault, all ? (DateTime?)null : DateTime.UtcNow.AddMinutes(-30));
                if (marked > 0) Log.Write("vault window: read-only mark put back on " + marked + " file(s) of the vault");
            }
            catch (Exception ex) { Log.Write("vault window: the read-only marks could not be checked: " + ex.Message); }
        }
        void SealSoon()
        {
            if (_sealSoon == null)
            {
                _sealSoon = new Timer { Interval = 8000 };
                _sealSoon.Tick += (o, e) => { _sealSoon.Stop(); Seal(false); };
            }
            _sealSoon.Stop();
            _sealSoon.Start();
        }
        void Do(Func<string> action)
        {
            string message;
            bool bad = false;
            Cursor = Cursors.WaitCursor;
            try { message = action(); }
            catch (VaultException ex) { message = ex.Message; bad = true; }
            catch (Exception ex)
            {
                Log.Write("vault window: " + ex);
                message = "That did not work: " + ex.Message + "\nDetails: " + Log.Path;
                bad = true;
            }
            finally { Cursor = Cursors.Default; }
            if (message == null) { message = _say.Text; bad = _say.ForeColor == Color.Firebrick; }
            Reload(message, bad);
            SealSoon();
        }

        VaultRow MustBePicked()
        {
            var r = Selected();
            if (r == null) throw new VaultException("Pick a document in the tree first.");
            return r;
        }
        VaultRef MustHaveVault()
        {
            return OpenVault(Settings.Load());
        }

        /// <summary>Everything under a document that the vault holds (and this person may see), each once.</summary>
        List<VaultRow> Inside(VaultRow top)
        {
            var seen = new HashSet<string>();
            var result = new List<VaultRow>();
            var todo = new Queue<VaultRow>();
            todo.Enqueue(top);
            while (todo.Count > 0)
            {
                foreach (var c in todo.Dequeue().Children)
                {
                    VaultRow child;
                    if (_rows.TryGetValue(c.Key, out child) && seen.Add(c.Key)) { result.Add(child); todo.Enqueue(child); }
                }
            }
            return result;
        }

        IModelDoc2 OpenDocOf(string path)
        {
            try { return string.IsNullOrEmpty(path) ? null : _sw.GetOpenDocumentByName(path) as IModelDoc2; } catch { return null; }
        }
        static string CopyPath(Settings s, VaultRow r) { return r.CadFile == "" ? "" : Path.Combine(WorkDir(s), r.CadFile); }
        /// <summary>The working copies of a document that can be open in SolidWorks: its model and its drawing.</summary>
        internal static List<string> CopyPaths(Settings s, VaultRow r)
        {
            var paths = new List<string>();
            if (r.CadFile != "") paths.Add(Path.Combine(WorkDir(s), r.CadFile));
            if (r.DrwFile != "") paths.Add(Path.Combine(WorkDir(s), r.DrwFile));
            return paths;
        }
        /// <summary>An open document follows the ownership: writable when it became yours, read-only when it is given back.</summary>
        void SetOpenDocsReadOnly(Settings s, IEnumerable<VaultRow> rows, bool readOnly)
        {
            foreach (var r in rows)
                foreach (var path in CopyPaths(s, r))
                {
                    var doc = OpenDocOf(path);
                    try { if (doc != null && doc.IsOpenedReadOnly() != readOnly) doc.SetReadOnlyState(readOnly); }
                    catch (Exception ex) { Log.Write("vault window: read-only state of " + Path.GetFileName(path) + ": " + ex.Message); }
                }
        }

        IModelDoc2 OpenFile(string path, bool readOnly)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            int type = ext == ".sldasm" ? (int)swDocumentTypes_e.swDocASSEMBLY : ext == ".slddrw" ? (int)swDocumentTypes_e.swDocDRAWING : (int)swDocumentTypes_e.swDocPART;
            int options = (int)swOpenDocOptions_e.swOpenDocOptions_Silent | (readOnly ? (int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly : 0);
            int errors = 0, warnings = 0;
            var doc = _sw.OpenDoc6(path, type, options, "", ref errors, ref warnings);
            if (doc == null)
            {
                string why = (errors & (int)swFileLoadError_e.swFutureVersion) != 0 ? ": it is saved in a newer SolidWorks than this one"
                    : (errors & (int)swFileLoadError_e.swFileWithSameTitleAlreadyOpen) != 0 ? ": a document with this file name is already open - close it first (SolidWorks holds one revision of a file at a time)" : "";
                throw new VaultException("SolidWorks could not open " + path + why + " (error " + errors + ").");
            }
            return doc;
        }

        string OpenItem(bool take)
        {
            var r = MustBePicked();
            var s = Settings.Load();
            var vault = OpenVault(s);
            string work = WorkDir(s);
            if (r.Kind == Vault.PlainKind)
            {
                // a plain file of any kind: a copy in the working folder (read-only until it is yours), opened by the
                // program Windows has for it
                if (take && !r.Mine) Vault.TakeOwnership(vault, r.Name, User, work);
                var copy = Vault.Checkout(vault, r.Name, work, User, new[] { Vault.PlainKind }).FirstOrDefault();
                if (copy == null) throw new VaultException("\"" + r.Name + "\" has no file in the vault.");
                try { System.Diagnostics.Process.Start(copy.Path); }
                catch (System.ComponentModel.Win32Exception) { return r.Name + " is copied to " + copy.Path + "; Windows has no program that opens it."; }
                Log.Write("vault window: the file " + r.Name + " opened from " + copy.Path + (take || r.Mine ? " (owned)" : " (read-only)"));
                return "Opened " + r.Name + (take || r.Mine ? ": yours to change; check it in when it is saved." : " (read-only: take ownership to change it).");
            }
            if (r.CadFile == "")
            {
                if (!r.Files.Contains("step")) throw new VaultException("\"" + r.Name + "\" has no file in the vault that SolidWorks opens.");
                var step = Vault.Checkout(vault, r.Name, work, User, new[] { "step" });
                return r.Name + " has no SolidWorks file in the vault. Its STEP model is copied to " + step[0].Path + " - open it with File > Open.";
            }
            string asked;
            // an older revision is picked in the box: that one is opened, to look at
            int wanted = PickedRevision(r);
            if (!take && wanted > 0 && wanted < r.Rev) return OpenOlder(vault, s, work, r, wanted);
            if (take && wanted > 0 && wanted < r.Rev)
            {
                var goBack = AskGoBackTo(vault, s, r, wanted);
                if (goBack == null) return null;
                if (goBack == true)
                {
                    if (!r.Mine) Vault.TakeOwnership(vault, r.Name, User, work);
                    string inside = BringInside(vault, work, r, RunningYear(), null, null);
                    var older = Vault.TakeOlderRevision(vault, r.Name, wanted, work, User);
                    var file = older.FirstOrDefault(c => c.Kind == "cad");
                    if (file == null) throw new VaultException("\"" + r.Name + "\" had no SolidWorks file at " + LabelOf(r, wanted) + ".");
                    OpenFile(file.Path, false);
                    Log.Write("vault window: " + r.Name + " taken and opened, gone back to " + LabelOf(r, wanted) + " (" + string.Join(", ", older.Select(c => c.Kind + " " + c.State)) + ")");
                    return "Opened " + r.Name + ", revision " + LabelOf(r, wanted) + ": gone back to it. You own it: check it in to make it the newest revision again; " + r.Label + " stays in the vault." + inside;
                }
            }
            _broughtLabel = null;
            var all = Bring(vault, work, r, take, out asked);
            if (all == null) return null;
            var got = all[0];
            OpenFile(got.Path, !got.Writable);
            // with a SolidWorks older than the newest file it is the last revision this SolidWorks can open that came
            string label = _broughtLabel ?? r.Label;
            Log.Write("vault window: opened " + r.Name + " " + label + " from " + got.Path + (got.Writable ? "" : " read-only") + ", " + Inside(r).Count(i => i.CadFile != "") + " files inside");
            string text = "Opened " + r.Name + ", revision " + label + ".";
            if (asked != "") text += asked;
            else if (got.State == "kept") text += " This is your own unfinished working copy, not the file of the vault.";
            else if (got.State == "replaced") text += " A changed file of that name in the working folder was older than the vault's and was replaced by it.";
            text += got.Writable ? " You own it: check it in when you are done." : " It is a read-only copy: take ownership before you change it.";
            return text;
        }

        /// <summary>The revision that came instead of the newest one at the last "open" (null = the newest came).</summary>
        string _broughtLabel;

        /// <summary>Opens an older revision of a document to look at: its files as they were at that revision are put
        /// into the working folder, read-only - an assembly opened there shows that revision too. The newest
        /// revision comes back with the next ordinary open. The vault is not touched.</summary>
        string OpenOlder(VaultRef vault, Settings s, string work, VaultRow r, int rev)
        {
            var record = Vault.ReadItem(vault, r.Name);
            if (record == null) throw new VaultException("\"" + r.Name + "\" is not in the vault.");
            string label = Vault.LabelAt(record, rev), running = RunningYear();
            string year = YearAt(vault, record, rev);
            if (SwFileVersion.IsNewer(year, running))
            {
                int last = RevisionHere(vault, record, running);
                throw new VaultException(label + " of " + r.Name + " is saved in SolidWorks " + year + ": SolidWorks " + running + " cannot open it."
                    + (last > 0 ? " The last revision it can open is " + Vault.LabelAt(record, last) + "." : ""));
            }
            if (Vault.FileAtRevision(vault, record, "cad", rev) == "") throw new VaultException("\"" + r.Name + "\" had no SolidWorks file at " + label + ".");
            // SolidWorks would go on showing what it has open: the file is replaced under it
            if (Vault.WorkRevision(work, r.CadFile) != rev)
                foreach (var path in CopyPaths(s, r))
                    if (OpenDocOf(path) != null) throw new VaultException("Close " + Path.GetFileName(path) + " in SolidWorks first (and the assemblies that show it): its file in the working folder is replaced by " + label + ".");
            var own = Vault.ShowOlderRevision(vault, r.Name, rev, work, User, new[] { "cad", "drw" }, true);
            var cad = own.FirstOrDefault(c => c.Kind == "cad");
            if (cad == null) throw new VaultException("\"" + r.Name + "\" had no SolidWorks file at " + label + ".");
            if (cad.State == "kept") throw new VaultException("The working folder holds your changed copy of " + r.CadFile + ": check it in or release it before opening an older revision.");
            string inside = BringInside(vault, work, r, running, null, null);
            OpenFile(cad.Path, !cad.Writable);
            Log.Write("vault window: opened the older revision " + r.Name + " " + label + " from " + cad.Path + (cad.Writable ? "" : " read-only") + " (" + string.Join(", ", own.Select(c => c.Kind + " " + c.State)) + ")");
            return "Opened " + r.Name + ", revision " + label + " (the newest is " + r.Label + "), in the working folder: assemblies opened there show this revision until the newest is opened again. The vault is not changed. Check in makes this revision the newest again; to change it first, take ownership." + inside;
        }

        string OpenDrawing()
        {
            var r = MustBePicked();
            var s = Settings.Load();
            var vault = OpenVault(s);
            string work = WorkDir(s);
            if (r.DrwFile == "") throw new VaultException("\"" + r.Name + "\" has no drawing in the vault.");
            string asked;
            var got = Bring(vault, work, r, false, out asked);
            if (got == null) return null;
            var drawing = got.FirstOrDefault(g => g.Kind == "drw");
            if (drawing == null) throw new VaultException("\"" + r.Name + "\" has no drawing in the vault.");
            OpenFile(drawing.Path, !drawing.Writable);
            return "Opened the drawing of " + r.Name + (drawing.Writable ? "." : " as a read-only copy.") + asked;
        }

        /// <summary>The files of the working folder that "open" of this document has to ask about (newer than the
        /// vault's), in a window; null when there are none.</summary>
        internal VaultNewerDialog MakeNewerDialog(VaultRef vault, string work, VaultRow r)
        {
            var wanted = Inside(r).Where(i => i.CadFile != "").Select(i => new KeyValuePair<string, string[]>(i.Name, new[] { "cad" })).ToList();
            wanted.Add(new KeyValuePair<string, string[]>(r.Name, new[] { "cad", "drw" }));
            var newer = wanted.SelectMany(w => Vault.NewerInWork(vault, w.Key, work, User, w.Value)).GroupBy(n => n.File, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            return newer.Count == 0 ? null : new VaultNewerDialog(work, newer);
        }
        static string Some(List<string> names) { return string.Join(", ", names.Take(3)) + (names.Count > 3 ? " and " + (names.Count - 3) + " more" : ""); }
        /// <summary>What is said after the person answered about the newer files ("" = nothing was asked).</summary>
        internal static string NewerSaid(List<string> keep, List<string> replace)
        {
            string text = "";
            if (keep.Count > 0) text += " Newer than the vault and left as " + (keep.Count == 1 ? "it is" : "they are") + ": " + Some(keep) + ".";
            if (replace.Count > 0) text += " Overwritten by the vault's file: " + Some(replace) + ".";
            return text;
        }

        /// <summary>What a check-in of these documents has to ask about first: DXF / PDF / STEP of the working folder
        /// that are newer than the vault's, in a window; null when there are none. Older ones are never taken and
        /// are not asked about.</summary>
        internal VaultNewerDialog MakeCheckInNewerDialog(VaultRef vault, string work, IEnumerable<string> names)
        {
            names = names.ToList();
            var sent = new HashSet<string>(names.SelectMany(n => Vault.SentExports(vault, work, n, false)).Select(e => e.File), StringComparer.OrdinalIgnoreCase);   // written by a send: they go in without a question
            var newer = names.SelectMany(n => Vault.NewerInWork(vault, n, work, User, Vault.ExportKinds)).Where(n => !sent.Contains(n.File)).GroupBy(n => n.File, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            return newer.Count == 0 ? null : new VaultNewerDialog(work, newer, true);
        }
        /// <summary>What is said after a check-in about the DXF / PDF / STEP of the working folder that did not go in ("" = there were none).</summary>
        internal static string LeftSaid(IEnumerable<VaultLeft> left)
        {
            var older = left.Where(l => l.Why == "older").Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var newer = left.Where(l => l.Why != "older").Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string text = "";
            if (older.Count > 0) text += " Older than the vault's and not taken: " + Some(older) + ".";
            if (newer.Count > 0) text += " Newer than the vault's and not taken: " + Some(newer) + ".";
            return text;
        }

        /// <summary>The "open" of the vault: the document, its drawing and every SolidWorks file inside it come to the
        /// working folder (SolidWorks looks for the parts of an assembly next to it). When the working folder holds
        /// files newer than the vault's, the person is asked first which of them the vault's file replaces.</summary>
        /// <returns>the copies of the document itself (its SolidWorks file first); null = the person cancelled, nothing was done</returns>
        List<VaultCopy> Bring(VaultRef vault, string work, VaultRow r, bool take, out string asked)
        {
            asked = "";
            // A file saved in a newer SolidWorks than the one running cannot be opened here. Then the newest revision
            // this SolidWorks can open is taken instead, for the document and for everything inside it.
            // The document itself is saved in a newer SolidWorks than the one running: it cannot be opened or changed
            // here. Its newest revision this SolidWorks can open comes instead, with everything inside it, into a folder
            // of its own - the working folder keeps the newest files.
            string running = RunningYear();
            var topRecord = running == "" ? null : Vault.ReadItem(vault, r.Name);
            if (topRecord != null && SwFileVersion.IsNewer(YearAt(vault, topRecord, Vault.I(topRecord, "rev")), running))
            {
                if (!take) return BringOlderFormat(vault, work, r, running, out asked);
                // Taking it with this SolidWorks means going back to the last revision it can open.
                var back = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (AskGoBack(vault, work, new[] { r }, back) == null) return null;
                if (!back.ContainsKey(r.Name))
                {
                    var shown = BringOlderFormat(vault, work, r, running, out asked);
                    asked += " Not taken.";
                    return shown;
                }
                if (!r.Mine) Vault.TakeOwnership(vault, r.Name, User, work);
                asked += BringInside(vault, work, r, running, null, null);
                var older = Vault.TakeOlderRevision(vault, r.Name, back[r.Name], work, User);
                asked += " Gone back to " + Vault.LabelAt(topRecord, back[r.Name]) + ", the last revision SolidWorks " + running + " can open: check it in to make it the newest revision again. "
                    + Vault.LabelAt(topRecord, Vault.I(topRecord, "rev")) + " stays in the vault.";
                Log.Write("vault window: " + r.Name + " taken with SolidWorks " + running + ": gone back to " + Vault.LabelAt(topRecord, back[r.Name]) + " (" + string.Join(", ", older.Select(c => c.Kind + " " + c.State)) + ")");
                return older;
            }
            List<string> keep = null, replace = null;
            using (var dlg = MakeNewerDialog(vault, work, r))
                if (dlg != null)
                {
                    if (dlg.ShowDialog(Owner) != DialogResult.OK) return null;
                    keep = dlg.Keep; replace = dlg.Replace;
                    Log.Write("vault window: open of " + r.Name + ": the working folder has newer files than the vault; left as they are: " + (keep.Count == 0 ? "none" : string.Join(", ", keep)) + "; overwritten by the vault's: " + (replace.Count == 0 ? "none" : string.Join(", ", replace)));
                    asked = NewerSaid(keep, replace);
                }
            if (take && !r.Mine)
            {
                var leave = AskAboutOlderUsers(vault, new[] { r });
                if (leave == null) return null;
                if (leave.Contains(r.Name)) { take = false; asked += " Left as it is, not taken: other assemblies still use it in an older SolidWorks."; }
            }
            if (take && !r.Mine) Vault.TakeOwnership(vault, r.Name, User, work);
            // The document opens here, but a part inside it may already be saved in a newer SolidWorks (it was changed
            // there for another assembly). That part comes as its newest revision this SolidWorks can open, read-only;
            // the document and the rest are worked on as always.
            asked += BringInside(vault, work, r, running, keep, replace);
            return Vault.Checkout(vault, r.Name, work, User, new[] { "cad", "drw" }, null, keep, replace);
        }

        /// <summary>The SolidWorks files inside a document come to the working folder with it. A part already saved in
        /// a newer SolidWorks than the one running comes as its newest revision this SolidWorks can open, read-only.</summary>
        /// <returns>what to tell the person about such parts ("" = nothing)</returns>
        string BringInside(VaultRef vault, string work, VaultRow r, string running, List<string> keep, List<string> replace)
        {
            string said = "";
            var frozen = new List<string>();
            var gone = new List<string>();
            var stuck = new List<string>();
            var chosen = new List<string>();
            foreach (var inner in Inside(r))
            {
                if (inner.CadFile == "") continue;
                var rec = Vault.ReadItem(vault, inner.Name);
                if (rec == null) continue;
                // A part that is open in SolidWorks stays the revision that is open: SolidWorks shows the open document
                // in the assembly, and its file is not replaced under it. A part that is not open comes as the newest
                // revision - or, when that is saved in a newer SolidWorks, as the last one this SolidWorks can open.
                string copy = Path.Combine(work, inner.CadFile);
                bool open = File.Exists(copy) && OpenDocOf(copy) != null;
                int at = open ? Vault.WorkRevision(work, inner.CadFile) : 0;
                if (open && (at <= 0 || at >= Vault.I(rec, "rev") || inner.Work == "current")) continue;   // open as the newest, or as the person's own work
                string why;
                int rev = SwFileVersion.InsideRevision(rec, at, running, Asker(vault, rec), out why);
                if (why == "chosen") { chosen.Add(inner.Name + " " + Vault.LabelAt(rec, rev)); continue; }
                if (open) continue;
                if (why == "release")
                {
                    if (rev == 0) { gone.Add(inner.Name); continue; }
                    // a copy that is nobody's work gives way; changed work the vault does not have stays, and it is said
                    var put = Vault.ShowOlderRevision(vault, inner.Name, rev, work, User, new[] { "cad" });
                    if (put.Any(c => c.State == "kept")) stuck.Add(inner.Name); else frozen.Add(inner.Name + " " + Vault.LabelAt(rec, rev));
                    continue;
                }
                Vault.Checkout(vault, inner.Name, work, User, new[] { "cad" }, null, keep, replace);
            }
            if (chosen.Count > 0)
            {
                Log.Write("vault window: open of " + r.Name + ": parts open in SolidWorks as an older revision, left as they are: " + string.Join(", ", chosen));
                said += " Open in SolidWorks as an older revision and left as it is: " + Some(chosen) + " (close it and open the assembly again to have the newest).";
            }
            if (frozen.Count + gone.Count + stuck.Count > 0)
            {
                Log.Write("vault window: open of " + r.Name + " with SolidWorks " + running + ": parts saved in a newer SolidWorks came as their last revision for this one: " + (frozen.Count == 0 ? "none" : string.Join(", ", frozen)) + "; none for this release: " + (gone.Count == 0 ? "none" : string.Join(", ", gone)) + "; changed copies of a newer SolidWorks left as they are: " + (stuck.Count == 0 ? "none" : string.Join(", ", stuck)));
                if (stuck.Count > 0) said += " A changed copy in the working folder is saved in a newer SolidWorks and was left as it is - SolidWorks " + running + " cannot show it: " + Some(stuck) + ".";
                if (frozen.Count > 0) said += " Saved in a newer SolidWorks and taken as the last revision SolidWorks " + running + " can open (read-only): " + Some(frozen) + ".";
                if (gone.Count > 0) said += " Not there for SolidWorks " + running + " (made in a newer SolidWorks): " + Some(gone) + ".";
            }
            return said;
        }

        /// <summary>The same thing done to several documents: each that is refused is named, the rest is done.
        /// <paramref name="done"/> has {0} for how many and {1} for the plural "s".</summary>
        static string ForEach(IEnumerable<VaultRow> docs, Action<VaultRow> act, string done)
        {
            int ok = 0;
            var not = new List<string>();
            foreach (var r in docs)
            {
                try { act(r); ok++; }
                catch (VaultException ex) { not.Add(r.Name + ": " + ex.Message); }
            }
            string text = string.Format(done, ok, ok == 1 ? "" : "s");
            if (not.Count > 0) throw new VaultException(text + "\nNot done: " + string.Join("; ", not.Take(5)) + (not.Count > 5 ? " and " + (not.Count - 5) + " more" : "") + ".");
            return text;
        }

        string Take(bool deep)
        {
            var many = Picked();
            if (many.Count > 1)
            {
                // every picked document that is free and yours to change; the others are left as they are
                var s2 = Settings.Load();
                var vault2 = OpenVault(s2);
                var free = many.Where(m => m.Owner == "" && m.Access == "write").ToList();
                var leaveMany = AskAboutOlderUsers(vault2, free);
                if (leaveMany == null) return null;
                var backMany = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var notBack = AskGoBack(vault2, WorkDir(s2), free, backMany);
                if (notBack == null) return null;
                free = free.Where(m => !leaveMany.Contains(m.Name) && !notBack.Contains(m.Name)).ToList();
                try { return ForEach(free, m => { Vault.TakeOwnership(vault2, m.Name, User, WorkDir(s2)); if (backMany.ContainsKey(m.Name)) Vault.TakeOlderRevision(vault2, m.Name, backMany[m.Name], WorkDir(s2), User); }, "{0} document{1} taken: yours to change now." + (backMany.Count > 0 ? " Gone back to the last revision this SolidWorks can open: " + Some(backMany.Keys.ToList()) + " - check in to make it the newest again." : "") + (free.Count < many.Count ? " " + (many.Count - free.Count) + " left as they were (owned already, or read only for you)." : "")); }
                finally { SetOpenDocsReadOnly(s2, free, false); }
            }
            var r = MustBePicked();
            var s = Settings.Load();
            var vault = OpenVault(s);
            string work = WorkDir(s);
            var wanted = new List<VaultRow> { r };
            if (deep) wanted.AddRange(Inside(r));
            var leave = AskAboutOlderUsers(vault, wanted.Where(w => !w.Mine));
            if (leave == null) return null;
            if (leave.Contains(r.Name)) return r.Name + " is left as it is: nothing was taken.";
            var back = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // an older revision is picked in the box: the person may want to go on from that one
            int from = PickedRevision(r);
            bool? goBack = from > 0 && from < r.Rev ? AskGoBackTo(vault, s, r, from) : false;
            if (goBack == null) return null;
            var stay = AskGoBack(vault, work, goBack == true ? wanted.Where(w => w != r) : wanted, back);
            if (stay == null) return null;
            if (stay.Contains(r.Name)) return r.Name + " is left as it is: nothing was taken.";
            if (goBack == true) back[r.Name] = from;
            Vault.TakeOwnership(vault, r.Name, User, work);
            if (goBack != true && !back.ContainsKey(r.Name) && r.CadFile != "" && HeldRevision(r) > 0) Vault.Checkout(vault, r.Name, work, User, new[] { "cad", "drw" });
            if (back.ContainsKey(r.Name)) Vault.TakeOlderRevision(vault, r.Name, back[r.Name], work, User);
            var mine = new List<VaultRow> { r };
            string text = r.Name + " is yours to change now.";
            if (goBack == true) text += " Gone back to " + LabelOf(r, from) + ": check it in to make it the newest revision again; " + r.Label + " stays in the vault.";
            if (deep)
            {
                var refused = new List<string>();
                foreach (var inner in Inside(r))
                {
                    if (leave.Contains(inner.Name)) continue;   // also used by an assembly of an older SolidWorks: the person left it as it is
                    if (stay.Contains(inner.Name)) continue;    // saved in a newer SolidWorks: the person did not go back for it
                    try
                    {
                        if (!inner.Mine) Vault.TakeOwnership(vault, inner.Name, User, work);
                        if (back.ContainsKey(inner.Name)) Vault.TakeOlderRevision(vault, inner.Name, back[inner.Name], work, User);
                        mine.Add(inner);
                    }
                    catch (VaultException) { refused.Add(inner.Name); }
                }
                text += " With it, " + (mine.Count - 1) + " document" + (mine.Count == 2 ? "" : "s") + " inside.";
                if (leave.Count > 0) text += " Left in the older SolidWorks format (used by other assemblies): " + Some(leave.ToList()) + ".";
                if (stay.Count > 0) text += " Saved in a newer SolidWorks and left as they are: " + Some(stay.ToList()) + ".";
                if (refused.Count > 0) text += " Not taken (owned by someone else, or not yours to change): " + string.Join(", ", refused.Take(6)) + (refused.Count > 6 ? " and " + (refused.Count - 6) + " more" : "") + ".";
            }
            if (back.Count > 0) text += " Gone back to the last revision this SolidWorks can open: " + Some(back.Keys.ToList()) + " - check in to make it the newest again; the newer revision stays in the vault.";
            SetOpenDocsReadOnly(s, mine, false);
            return text;
        }

        string Release()
        {
            var many = Picked();
            if (many.Count > 1)
            {
                // only your own: taking a document away from someone else is done one at a time, with a question
                var s2 = Settings.Load();
                var vault2 = OpenVault(s2);
                var mine = many.Where(m => m.Mine).ToList();
                try { return ForEach(mine, m => Vault.ReleaseOwnership(vault2, m.Name, User, false, WorkDir(s2)), "{0} document{1} released. Nothing was checked in."); }
                finally { SetOpenDocsReadOnly(s2, mine, true); }
            }
            var r = MustBePicked();
            var s = Settings.Load();
            bool others = !r.Mine;
            if (others && MessageBox.Show(Owner, r.Name + " is owned by " + r.Owner + ".\nTake the ownership away? Changes that were not checked in stay only in that person's working folder.", "Release ownership", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return null;
            Vault.ReleaseOwnership(OpenVault(s), r.Name, User, others, WorkDir(s));
            if (!others) SetOpenDocsReadOnly(s, new[] { r }, true);
            return r.Name + " is free again. Nothing was checked in.";
        }

        string AddNote()
        {
            var r = MustBePicked();
            string text = VaultUi.Ask(Owner, "Add note - " + r.Name, "A note for everyone who looks at this document:", "", true);
            if (string.IsNullOrEmpty(text)) return null;
            Vault.AddNote(MustHaveVault(), User, r.Name, text);
            return "The note is on " + r.Name + ".";
        }

        string ChangeProject()
        {
            var many = Picked();
            if (many.Count > 1)
            {
                var projects = many.Select(m => m.Project).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string target = VaultUi.PickProject(Owner, "Change project - " + many.Count + " documents", _list.Projects, projects.Count == 1 ? projects[0] : "");
                return target == null ? null : MoveDocuments(many, target);
            }
            var r = MustBePicked();
            string to = VaultUi.PickProject(Owner, "Change project - " + r.Name, _list.Projects, r.Project);
            if (to == null || string.Equals(to, r.Project, StringComparison.OrdinalIgnoreCase)) return null;
            Vault.ChangeProject(MustHaveVault(), User, r.Name, to);
            return r.Name + " is now in " + (to == "" ? "no project" : "the project " + to) + ".";
        }

        // ---------------- projects: made here, and filled by dragging ----------------
        string NewProject(string parent)
        {
            string name = VaultUi.Ask(Owner, "New project", parent == "" ? "Name of the new project:" : "Name of the new project inside " + parent + ":");
            if (string.IsNullOrEmpty(name)) return null;
            return MakeProject(parent, name);
        }
        internal string MakeProject(string parent, string name)
        {
            if (name.Contains("/") || name.Contains("\\")) throw new VaultException("A project name cannot contain / or \\.");
            string made = Vault.AddProject(MustHaveVault(), User, parent == "" ? name : parent + "/" + name);
            _pickAfter = "p:" + made;
            return "The project " + made + " is made. Drag documents onto it, or right-click it and choose Check in Active Document Here.";
        }

        string PickedProject()
        {
            string p = SelectedTag().StartsWith("p:") ? SelectedTag().Substring(2) : "";
            if (p == "") throw new VaultException("Pick a project in the tree first.");
            return p;
        }
        string RenameProject()
        {
            string p = PickedProject();
            string name = VaultUi.Ask(Owner, "Rename project", "New name of " + p + ":", Vault.LeafProject(p));
            if (string.IsNullOrEmpty(name) || name == Vault.LeafProject(p)) return null;
            if (name.Contains("/") || name.Contains("\\")) throw new VaultException("A project name cannot contain / or \\.");
            string parent = Vault.ParentProject(p);
            string to = parent == "" ? name : parent + "/" + name;
            Vault.RenameProject(MustHaveVault(), User, p, to);
            _pickAfter = "p:" + to;
            return "The project " + p + " is now called " + name + ".";
        }
        string DeleteProject()
        {
            string p = PickedProject();
            if (MessageBox.Show(Owner, "Delete the project " + p + "?\n\nOnly an empty project can be deleted: no documents and no projects inside.", "Delete project", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return null;
            Vault.DeleteProject(MustHaveVault(), User, p);
            return "The project " + p + " is deleted.";
        }

        /// <summary>The project a drop on that row goes into: the project itself, the project the document under the
        /// mouse sits in, "" for the top of the vault and for "no project"; null when it is not a place at all.</summary>
        internal static string DropProject(TreeNode over)
        {
            for (var n = over; n != null; n = n.Parent)
            {
                string t = n.Tag as string ?? "";
                if (t.StartsWith("p:")) return t.Substring(2);
                if (t == "v:") return "";
            }
            return null;
        }
        static TreeNode DropNode(TreeNode over)
        {
            for (var n = over; n != null; n = n.Parent) { string t = n.Tag as string ?? ""; if (t.StartsWith("p:") || t == "v:") return n; }
            return null;
        }
        /// <summary>What can be dragged: a project, and a document where it sits in its project. A document shown
        /// inside an assembly is not dragged - that would not take it out of the assembly.</summary>
        internal static bool CanDrag(TreeNode n)
        {
            string t = n == null ? "" : n.Tag as string ?? "";
            if (t.StartsWith("p:")) return t.Length > 2;
            if (!t.StartsWith("d:") || n.Parent == null) return false;
            return (n.Parent.Tag as string ?? "").StartsWith("p:");
        }

        void StartDrag(ItemDragEventArgs e)
        {
            var node = e.Item as TreeNode;
            if (e.Button != MouseButtons.Left || _vault == null || !CanDrag(node)) return;
            if (!_marks.Contains(node)) _tree.SelectedNode = node;   // one of several picked rows is dragged: they all go
            try { _tree.DoDragDrop(node, DragDropEffects.Move); }
            catch (Exception ex) { Log.Write("vault window: the drag failed: " + ex.Message); }
            finally { Mark(null); }
        }

        /// <summary>Would this drop be done? <paramref name="why"/> says why not, when there is something to say.</summary>
        internal bool DropAllowed(string tag, string target, out string why)
        {
            why = "";
            if (_vault == null || target == null || tag == null) return false;
            if (tag.StartsWith("d:"))
            {
                VaultRow r;
                if (!_rows.TryGetValue(tag.Substring(2), out r) || string.Equals(r.Project, target, StringComparison.OrdinalIgnoreCase)) return false;
                if (r.Owner != "" && !r.Mine) { why = r.Name + " is owned by " + r.Owner + ": it stays where it is."; return false; }
                if (r.Access != "write") { why = "You may not move " + r.Name + ": it is read only for you."; return false; }
                if (!Vault.AccessOf(_vault, User, target).CanWrite) { why = "You may not put documents into " + (target == "" ? "the vault outside a project" : "the project " + target) + "."; return false; }
                return true;
            }
            if (!tag.StartsWith("p:") || tag.Length == 2) return false;
            string p = tag.Substring(2);
            if (string.Equals(Vault.ParentProject(p), target, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(p, target, StringComparison.OrdinalIgnoreCase) || target.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)) { why = "A project cannot be moved into itself."; return false; }
            if (!Vault.CanManageIn(_vault, User, Vault.ParentProject(p)) || !Vault.CanManageIn(_vault, User, target)) { why = "Moving a project takes \"manage\" where it is and where it goes."; return false; }
            return true;
        }

        void Mark(TreeNode node)
        {
            if (node == _dropMark) return;
            try { if (_dropMark != null && _dropMark.TreeView != null) { _dropMark.BackColor = _dropMarkBack; _dropMark.ForeColor = _dropMarkFore; } } catch { }
            _dropMark = node;
            if (node == null) return;
            _dropMarkBack = node.BackColor; _dropMarkFore = node.ForeColor;
            node.BackColor = SystemColors.Highlight; node.ForeColor = SystemColors.HighlightText;
        }

        void DragOverTree(DragEventArgs e)
        {
            var from = e.Data.GetData(typeof(TreeNode)) as TreeNode;
            var at = _tree.PointToClient(new Point(e.X, e.Y));
            var over = _tree.GetNodeAt(at);
            if (over != null)
            {
                // the tree scrolls while something is dragged near its top or bottom, and a closed project opens when the mouse waits on it
                if (at.Y < 22 && over.PrevVisibleNode != null) over.PrevVisibleNode.EnsureVisible();
                else if (at.Y > _tree.ClientSize.Height - 22 && over.NextVisibleNode != null) over.NextVisibleNode.EnsureVisible();
                if (over != _hover) { _hover = over; _hoverSince = System.Environment.TickCount; }
                else if (!over.IsExpanded && over.Nodes.Count > 0 && (over.Tag as string ?? "").StartsWith("p:") && System.Environment.TickCount - _hoverSince > 700) over.Expand();
            }
            string why = "";
            bool ok = false;
            if (from != null && from.TreeView == _tree)
            {
                // several rows dragged together: the drop is offered when at least one of them may go there
                foreach (string tag in DragTags(from)) { string w; if (DropAllowed(tag, DropProject(over), out w)) { ok = true; why = ""; break; } if (why == "") why = w; }
            }
            e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
            Mark(ok ? DropNode(over) : null);
            if (why != "" && _say.Text != why) Say(why, true);
        }

        void DropOnTree(DragEventArgs e)
        {
            var from = e.Data.GetData(typeof(TreeNode)) as TreeNode;
            string target = DropProject(_tree.GetNodeAt(_tree.PointToClient(new Point(e.X, e.Y))));
            Mark(null);
            if (from == null || from.TreeView != _tree || target == null) return;
            var tags = DragTags(from);
            // done after the drop itself has ended: a question asked in the middle of a drop would hold the mouse of SolidWorks
            BeginInvoke((Action)(() => Do(() => DroppedMany(tags, target, true))));
        }

        /// <summary>What a drag of that row carries: the row itself, or - when it is one of several picked documents -
        /// all of them that sit in their project.</summary>
        internal List<string> DragTags(TreeNode from)
        {
            if (_marks.Contains(from)) return _marks.Where(CanDrag).Select(n => (string)n.Tag).Distinct().ToList();
            return new List<string> { from.Tag as string ?? "" };
        }
        internal string DroppedMany(IList<string> tags, string target, bool ask)
        {
            if (tags.Count == 1) return Dropped(tags[0], target, ask);
            return MoveDocuments(tags.Where(t => t.StartsWith("d:") && _rows.ContainsKey(t.Substring(2))).Select(t => _rows[t.Substring(2)]).ToList(), target);
        }

        /// <summary>A document dropped on a project goes into it; a project dropped on a project (or on the vault)
        /// moves there with everything in it. null = nothing to do.</summary>
        internal string Dropped(string tag, string target, bool ask)
        {
            string why;
            if (!DropAllowed(tag, target, out why)) { if (why != "") throw new VaultException(why); return null; }
            var vault = MustHaveVault();
            if (tag.StartsWith("d:"))
            {
                var r = _rows[tag.Substring(2)];
                Vault.ChangeProject(vault, User, r.Name, target);
                return r.Name + " is now in " + (target == "" ? "no project" : "the project " + target) + ".";
            }
            string p = tag.Substring(2);
            string to = target == "" ? Vault.LeafProject(p) : target + "/" + Vault.LeafProject(p);
            if (ask && MessageBox.Show(Owner, "Move the project " + p + ", with everything in it, " + (target == "" ? "to the top of the vault" : "into " + target) + "?", "Move project", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return null;
            Vault.RenameProject(vault, User, p, to);
            _pickAfter = "p:" + to;
            return "The project " + p + " is now " + to + ".";
        }

        /// <summary>Several documents into one project. The ones already there are passed over; the ones that may not
        /// be moved (owned by someone else, read only) are named, and the rest is moved.</summary>
        internal string MoveDocuments(IList<VaultRow> docs, string target)
        {
            var vault = MustHaveVault();
            var going = docs.Where(d => !string.Equals(d.Project, target, StringComparison.OrdinalIgnoreCase)).ToList();
            string where = target == "" ? "no project" : "the project " + target;
            if (going.Count == 0) return "They are in " + where + " already.";
            return ForEach(going, d => Vault.ChangeProject(vault, User, d.Name, target), "{0} document{1} moved to " + where + ".");
        }

        string Delete()
        {
            var many = Picked();
            if (many.Count > 1)
            {
                if (MessageBox.Show(Owner, "Take these " + many.Count + " documents out of the vault?\n\n" + string.Join("\n", many.Take(12).Select(m => m.Name)) + (many.Count > 12 ? "\n... and " + (many.Count - 12) + " more" : "") + "\n\nNothing is destroyed: their folders with every revision move to the \"deleted\" folder of the vault.", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return null;
                var vault2 = MustHaveVault();
                return ForEach(many, m => Log.Write("vault window: " + m.Name + " moved to " + Vault.DeleteItem(vault2, User, m.Name)), "{0} document{1} taken out of the vault. The files are kept in its \"deleted\" folder.");
            }
            var r = MustBePicked();
            if (MessageBox.Show(Owner, "Take " + r.Name + " out of the vault?\n\nNothing is destroyed: its folder with every revision moves to the \"deleted\" folder of the vault.", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return null;
            string where = Vault.DeleteItem(MustHaveVault(), User, r.Name);
            Log.Write("vault window: " + r.Name + " moved to " + where);
            return r.Name + " is out of the vault. Its files are kept in " + where + ".";
        }

        string ExplainAccess()
        {
            var vault = MustHaveVault();
            var r = Selected();
            string project = SelectedProject() ?? "";
            var a = Vault.AccessOf(vault, User, project);
            string what = a.Admin ? "everything: you administer the vault" : a.Level == "manage" ? "open, take ownership, check in, move documents - and make, rename, move and delete the projects inside" : a.Level == "write" ? "open, take ownership, check in, move documents between projects you may write to" : a.Level == "read" ? "open and look; not change" : "nothing: it is not shown to you";
            MessageBox.Show(Owner, (r != null ? r.Name + "\n" : "") + "Project: " + (project == "" ? VaultUi.NoProject : project) + "\n\nYou (" + User + ") may: " + what + ".\nWhy: " + a.Why + ".\n\nAccess is set by an administrator of the vault, in the Connector.", "Explain access", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }

        string Info()
        {
            var r = MustBePicked();
            var vault = MustHaveVault();
            using (var f = new VaultInfoForm(vault, r, _rows, Vault.AccessOf(vault, User, r.Project).Why, ReleaseAsker(vault, r))) f.ShowDialog(Owner);
            return null;
        }
        /// <summary>For the information window, about revisions the vault was not told the release of: SolidWorks is
        /// asked about the vault's own file of that revision (once for a file). Nothing is written.</summary>
        Func<int, string> ReleaseAsker(VaultRef vault, VaultRow r)
        {
            return Asker(vault, Vault.ReadItem(vault, r.Name));
        }
        /// <summary>Asks SolidWorks about the file a document had at a revision (once for a file).</summary>
        Func<int, string> Asker(VaultRef vault, Dictionary<string, object> record)
        {
            return rev =>
            {
                string path = Vault.FileAtRevision(vault, record, "cad", rev);
                if (string.IsNullOrEmpty(path)) return "";
                string year;
                if (!_formatSeen.TryGetValue(path, out year)) _formatSeen[path] = year = SavedIn(path);
                return year;
            };
        }
        /// <summary>For the window check: the information window of the picked document, not shown.</summary>
        internal VaultInfoForm MakeInfo()
        {
            var r = MustBePicked();
            return new VaultInfoForm(_vault, r, _rows, Vault.AccessOf(_vault, User, r.Project).Why);
        }

        // ---------------- check-in ----------------
        /// <summary>The picked document and what inside it is yours: your saved working copies become the next revisions.
        /// Documents with unsaved changes are saved first.</summary>
        string CheckInSelected()
        {
            var r = MustBePicked();
            if (!r.Mine) throw new VaultException("Take ownership of \"" + r.Name + "\" before checking it in.");
            var s = Settings.Load();
            var vault = OpenVault(s);
            string work = WorkDir(s);
            var mine = new List<VaultRow> { r };
            mine.AddRange(Inside(r).Where(i => i.Mine));
            foreach (var row in mine) foreach (var path in CopyPaths(s, row)) SaveIfChanged(OpenDocOf(path), Path.GetFileName(path));
            var docs = new List<VaultCheckInDoc>();
            foreach (var row in mine)
            {
                var state = Vault.WorkState(vault, row.Name, work);
                var sent = Vault.SentExports(vault, work, row.Name);
                var record = Vault.ReadItem(vault, row.Name);
                int backTo = row.CadFile != "" && Vault.CopyStand(vault, row.Name, "cad", work) == "older" ? Vault.OlderCopyRevision(work, row.CadFile) : 0;
                bool changed = state.ContainsValue("modified") || sent.Count > 0 || backTo > 0;
                // which SolidWorks the changed working copy is saved in goes into the vault with the revision
                string cadState;
                string savedIn = backTo > 0 || (state.TryGetValue("cad", out cadState) && cadState == "modified") ? SavedIn(CopyPath(s, row)) : "";
                docs.Add(new VaultCheckInDoc
                {
                    Name = row.Name, CadPath = CopyPath(s, row), IsAssembly = row.Kind == "assembly", Revision = row.Label,
                    State = changed ? "changed" : "release",
                    Says = changed ? (backTo > 0 ? "goes back to " + Vault.LabelAt(record, backTo) + ": " : "") + "next revision " + Vault.NextLabel(record, false) + (backTo > 0 ? "; " + row.Label + " stays in the vault" : "") + SentSaid(sent) + (savedIn == "" ? "" : "; SolidWorks " + savedIn) : "no changes - only the ownership is given back",
                    CadVersion = savedIn,
                });
            }
            using (var dlg = new VaultCheckInDialog(r.Name, docs, _list.Projects, r.Project))
            {
                if (dlg.ShowDialog(Owner) != DialogResult.OK) return null;
                return Run(vault, s, docs, dlg, mine);
            }
        }

        /// <summary>For the list of a check-in: which exports of the last send go in with the document.</summary>
        internal static string SentSaid(List<VaultSent> sent)
        {
            return sent == null || sent.Count == 0 ? "" : ", with the " + string.Join(" / ", sent.Select(e => e.Kind.ToUpperInvariant())) + " of the last send";
        }

        void SaveIfChanged(IModelDoc2 doc, string name)
        {
            if (doc == null || !doc.GetSaveFlag()) return;
            int errors = 0, warnings = 0;
            if (!doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings))
                throw new VaultException("SolidWorks could not save " + name + " (error " + errors + "), so nothing was checked in.");
        }

        /// <summary>Does what the check-in dialog was told: new documents go in, changed ones become the next revision
        /// (ownership is taken for the person when the document was free), unchanged ones only give the ownership back.</summary>
        string Run(VaultRef vault, Settings s, List<VaultCheckInDoc> docs, VaultCheckInDialog dlg, List<VaultRow> rows)
        {
            string work = WorkDir(s);
            var done = new List<string>();
            var problems = new List<string>();
            // DXF / PDF / STEP of the working folder that are newer than the vault's go in only on the person's word
            List<string> take = null;
            var left = new List<VaultLeft>();
            using (var ask = MakeCheckInNewerDialog(vault, work, docs.Where(x => x.Picked && (x.State == "changed" || x.State == "release")).Select(x => x.Name)))
                if (ask != null)
                {
                    if (ask.ShowDialog(Owner) != DialogResult.OK) return null;
                    take = ask.Ticked;
                    Log.Write("vault window: check-in: the working folder has DXF / PDF / STEP newer than the vault's; taken: " + (take.Count == 0 ? "none" : string.Join(", ", take)) + "; not taken: " + (ask.Keep.Count == 0 ? "none" : string.Join(", ", ask.Keep)));
                }
            var fresh = docs.Where(d => d.Picked && d.State == "new").ToList();
            if (fresh.Count > 0)
            {
                foreach (var d in fresh) d.Entry.Project = dlg.Project;
                foreach (var d in fresh) foreach (var e in Vault.SentExports(vault, work, d.Name)) d.Entry.Files[e.Kind] = e.Path;   // the exports of the last send come in with the document
                var report = Vault.Checkin(vault, fresh.Select(d => d.Entry), User, null, dlg.Note == "" ? "added from SolidWorks" : dlg.Note);
                Vault.NoteSent(vault, User, fresh.SelectMany(d => Vault.SentExports(vault, work, d.Name, false)));
                if (report.Added.Count > 0) done.Add(report.Added.Count + " new");
                if (report.Denied.Count > 0) problems.Add("you may not put documents into " + (dlg.Project == "" ? "the vault outside a project" : "the project " + dlg.Project) + " (" + report.Denied.Count + " left out)");
                if (report.Missing.Count > 0) problems.Add("file not found: " + string.Join(", ", report.Missing.Take(4)));
            }
            int released = 0;
            foreach (var d in docs.Where(x => x.Picked && (x.State == "changed" || x.State == "release")))
            {
                try
                {
                    if (Vault.OwnerOf(vault, d.Name) == "") Vault.TakeOwnership(vault, d.Name, User, work);
                    Dictionary<string, string> files = null;
                    if (d.Entry != null)
                    {
                        files = new Dictionary<string, string>();
                        if (d.CadPath != "") files["cad"] = d.CadPath;
                        if (d.DrawingPath != "") files["drw"] = d.DrawingPath;
                    }
                    var result = Vault.CheckinWorkWithSent(vault, d.Name, work, User, dlg.Note, dlg.Keep, files, d.Entry != null && d.IsAssembly ? d.Entry.Children : null, dlg.Major, take, left,
                        cadVersion: d.Entry != null ? d.Entry.CadVersion : d.CadVersion == "" ? null : d.CadVersion);
                    if (result.Value.Count > 0) done.Add(d.Name + " -> " + Vault.LabelAt(Vault.ReadItem(vault, d.Name), result.Key)); else released++;
                }
                catch (VaultException ex) { problems.Add(d.Name + ": " + ex.Message); }
            }
            if (!dlg.Keep && rows != null) SetOpenDocsReadOnly(s, rows, true);
            Log.Write("vault window: check-in: " + (done.Count > 0 ? string.Join("; ", done) : "nothing new") + (problems.Count > 0 ? " | problems: " + string.Join("; ", problems) : "")
                + (left.Count > 0 ? " | DXF / PDF / STEP of the working folder not taken: " + string.Join(", ", left.Select(l => l.File + " (" + l.Why + " than the vault's)")) : ""));
            string text = done.Count > 0 ? "Checked in: " + string.Join("; ", done.Take(8)) + (done.Count > 8 ? " and " + (done.Count - 8) + " more" : "") + "." : "No new revision was made.";
            if (released > 0 && !dlg.Keep) text += " Unchanged, ownership given back: " + released + ".";
            text += LeftSaid(left);
            if (problems.Count > 0) throw new VaultException(text + "\nNot done: " + string.Join("; ", problems.Take(5)) + (problems.Count > 5 ? " and " + (problems.Count - 5) + " more" : "") + ".");
            return text;
        }

        /// <summary>The document open in SolidWorks - and, for an assembly, every part and sub-assembly in it - with what
        /// would happen to each: new documents go into the chosen project, changed ones become the next revision.</summary>
        string CheckInActive(string project)
        {
            var s = Settings.Load();
            var vault = OpenVault(s);
            var model = _sw.ActiveDoc as IModelDoc2;
            if (model == null) throw new VaultException("No document is open in SolidWorks.");
            string rootPath = model.GetPathName() ?? "";
            if (rootPath == "") throw new VaultException("Save the document first: the vault knows a document by its file name.");
            if (model.GetType() == (int)swDocumentTypes_e.swDocDRAWING) return CheckInDrawing(vault, s, model, rootPath);
            return CheckInModel(vault, s, model, rootPath, project, null);
        }

        /// <param name="rootDrawing">the drawing of the document itself, when it is not the one lying next to it; null = the usual rule</param>
        string CheckInModel(VaultRef vault, Settings s, IModelDoc2 model, string rootPath, string project, string rootDrawing)
        {
            SaveIfChanged(model, Path.GetFileNameWithoutExtension(rootPath));
            var docs = ReadOpenDocument(vault, model, rootPath, rootDrawing);
            if (project == null)
            {
                var known = Vault.ReadItem(vault, Path.GetFileNameWithoutExtension(rootPath));
                project = known != null ? Vault.S(known, "project") : (SelectedProject() ?? "");
            }
            using (var dlg = new VaultCheckInDialog(Path.GetFileName(rootPath), docs, _list.Projects, project))
            {
                if (dlg.ShowDialog(Owner) != DialogResult.OK) return null;
                return Run(vault, s, docs, dlg, null);
            }
        }

        /// <summary>The active document is a drawing: it is given to the document it belongs to. The model it shows is
        /// offered first; the person may pick any other document of the vault. A model the vault does not hold yet can
        /// go in at once, with this drawing.</summary>
        string CheckInDrawing(VaultRef vault, Settings s, IModelDoc2 drawing, string drawingPath)
        {
            SaveIfChanged(drawing, Path.GetFileName(drawingPath));
            IModelDoc2 shown = null;
            string shownPath = "", shownName = "";
            try
            {
                var view = ((IDrawingDoc)drawing).GetFirstView() as IView;   // the first "view" is the sheet itself
                for (; view != null && shown == null; view = view.GetNextView() as IView)
                {
                    shown = view.ReferencedDocument as IModelDoc2;
                    if (shown == null) continue;
                    shownPath = shown.GetPathName() ?? "";
                    shownName = shownPath == "" ? "" : VaultNameOf(shownPath, view.ReferencedConfiguration ?? "");
                }
            }
            catch (Exception ex) { Log.Write("vault window: the model of the drawing could not be read: " + ex.Message); }
            Log.Write("vault window: check-in of the drawing " + drawingPath + "; it shows " + (shownName == "" ? "(no model)" : shownName));
            if (shown != null && shownName != "" && !IsLibraryPath(shownPath) && Vault.ReadItem(vault, shownName) == null)
            {
                var answer = MessageBox.Show(Owner, "This drawing shows " + shownName + ", which is not in the vault yet.\n\n"
                    + "Yes - check " + shownName + " in now, with this drawing.\n"
                    + "No - give the drawing to a document the vault already holds.", "Check in the drawing", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) return null;
                if (answer == DialogResult.Yes) return CheckInModel(vault, s, shown, shownPath, SelectedProject() ?? "", drawingPath);
            }
            using (var dlg = MakeDrawingDialog(drawingPath, shownName))
            {
                if (dlg.ShowDialog(Owner) != DialogResult.OK) return null;
                return AttachDrawingTo(drawingPath, dlg.PickedName, dlg.Note, dlg.Keep);
            }
        }

        /// <summary>The window that asks which document a drawing belongs to. Offered first: the model the drawing
        /// shows; without it, the document with the drawing's file name; without that, what is picked in the tree.</summary>
        internal VaultDrawingDialog MakeDrawingDialog(string drawingPath, string shownName)
        {
            VaultRow guess = null;
            string hint;
            if (!string.IsNullOrEmpty(shownName) && _rows.TryGetValue(Vault.KeyOf(shownName), out guess))
                hint = "This drawing shows " + guess.Name + ". Pick another document if the drawing belongs elsewhere.";
            else
            {
                if (!_rows.TryGetValue(Vault.KeyOf(Path.GetFileNameWithoutExtension(drawingPath)), out guess)) guess = Selected();
                hint = string.IsNullOrEmpty(shownName) ? "Pick the document this drawing belongs to."
                    : "The model this drawing shows (" + shownName + ") is not in the vault. Pick the document the drawing belongs to.";
            }
            return new VaultDrawingDialog(Path.GetFileName(drawingPath), _list.Items, guess == null ? "" : guess.Name, hint, User);
        }

        /// <summary>The drawing file becomes the drawing of that document, as its next revision. The vault names its copy
        /// after the document; a drawing that is not the working copy itself stays where it is, untouched.</summary>
        internal string AttachDrawingTo(string drawingPath, string name, string note, bool keep)
        {
            var s = Settings.Load();
            var vault = OpenVault(s);
            string work = WorkDir(s);
            var done = Vault.AttachDrawing(vault, name, drawingPath, work, User, note, keep);
            var record = Vault.ReadItem(vault, name);
            string label = Vault.LabelAt(record, done.Key);
            var row = Vault.List(vault, work, User).Items.FirstOrDefault(r => r.Name == Vault.S(record, "name"));
            string stored = row != null && row.DrwFile != "" ? row.DrwFile : Path.GetFileName(drawingPath);   // the vault names its copy after the document
            bool isCopy = string.Equals(Path.GetFullPath(drawingPath), Path.GetFullPath(Path.Combine(work, stored)), StringComparison.OrdinalIgnoreCase);
            Log.Write("vault window: " + drawingPath + " checked in as the drawing of " + name + " -> " + label + " (" + string.Join(", ", done.Value) + ")");
            string text = Path.GetFileName(drawingPath) + " is the drawing of " + name + " now, revision " + label + ".";
            var also = done.Value.Where(k => k != "drw").ToList();
            if (also.Count > 0) text += " Your changed working copy went in with it: " + string.Join(", ", also) + ".";
            if (isCopy)
            {
                // the drawing open in SolidWorks is the working copy: it follows the ownership, like the model
                var doc = OpenDocOf(drawingPath);
                try { if (doc != null && doc.IsOpenedReadOnly() == keep) doc.SetReadOnlyState(!keep); }
                catch (Exception ex) { Log.Write("vault window: read-only state of " + Path.GetFileName(drawingPath) + ": " + ex.Message); }
            }
            else text += " The vault keeps its own copy" + (string.Equals(stored, Path.GetFileName(drawingPath), StringComparison.OrdinalIgnoreCase) ? "" : " (as " + stored + ")") + ": to change the drawing later, open it from the vault.";
            _pickAfter = "d:" + Vault.KeyOf(Vault.S(record, "name"));
            return text;
        }

        /// <summary>Every file of the open document once, with how many of each sits directly in each assembly, and
        /// what the vault knows about it.</summary>
        /// <summary>The release year of the SolidWorks this add-in runs in ("2016"); "" when it cannot be told.</summary>
        string RunningYear()
        {
            try { return _sw == null ? "" : SwFileVersion.YearOfRunning(_sw.RevisionNumber()); } catch { return ""; }
        }
        /// <summary>The document and every document inside it that has a SolidWorks file.</summary>
        List<string> WithInside(VaultRow r)
        {
            return Inside(r).Where(i => i.CadFile != "").Select(i => i.Name).Concat(new[] { r.Name }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        readonly Dictionary<string, string> _formatSeen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The release the vault's SolidWorks file of a document is saved in: what the vault recorded, else
        /// SolidWorks is asked about the file (once for a file).</summary>
        string FormatOf(VaultRef vault, Dictionary<string, object> record)
        {
            return record == null ? "" : YearAt(vault, record, Vault.I(record, "rev"));
        }
        /// <summary>The release the SolidWorks file of a document is saved in at a revision: what the vault recorded,
        /// else SolidWorks is asked about the file of that revision.</summary>
        string YearAt(VaultRef vault, Dictionary<string, object> record, int rev) { return SwFileVersion.YearAt(record, rev, Asker(vault, record)); }
        /// <summary>The newest revision of a document that the SolidWorks running can open (0 = none).</summary>
        int RevisionHere(VaultRef vault, Dictionary<string, object> record, string running) { return SwFileVersion.RevisionFor(record, running, Asker(vault, record)); }

        /// <summary>Before documents are taken to be changed with a SolidWorks newer than their files: some of them may
        /// also be parts of assemblies still saved in the older SolidWorks. Saved here, they could no longer be opened
        /// there. The person is told which and decides.</summary>
        /// <returns>the names to leave as they are (not taken); null = the person cancelled, nothing is taken</returns>
        HashSet<string> AskAboutOlderUsers(VaultRef vault, IEnumerable<VaultRow> taking)
        {
            var leave = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string running = RunningYear();
            var rows = taking.Where(t => t.CadFile != "").ToList();
            if (running == "" || rows.Count == 0 || _list == null) return leave;
            var takingKeys = new HashSet<string>(rows.Select(t => t.Key));
            var held = new List<string>();
            foreach (var row in rows)
            {
                var users = _list.Items.Where(a => !takingKeys.Contains(a.Key) && a.CadFile != "" && a.Children.Any(c => c.Key == row.Key)).ToList();
                if (users.Count == 0) continue;
                string docYear = FormatOf(vault, Vault.ReadItem(vault, row.Name));
                if (!SwFileVersion.IsNewer(running, docYear)) continue;
                var older = SwFileVersion.OlderUsers(running, docYear, users.Select(u => new KeyValuePair<string, string>(u.Name, FormatOf(vault, Vault.ReadItem(vault, u.Name)))));
                if (older.Count == 0) continue;
                leave.Add(row.Name);
                held.Add(row.Name + "  (in " + Some(older) + ")");
            }
            if (held.Count == 0) return leave;
            Log.Write("vault window: taking with SolidWorks " + running + ": also used by assemblies of an older SolidWorks: " + string.Join("; ", held));
            var answer = MessageBox.Show(Owner,
                (held.Count == 1 ? "This document is" : "These " + held.Count + " documents are") + " also used by assemblies still saved in an older SolidWorks:\n\n" + string.Join("\n", held.Take(12)) + (held.Count > 12 ? "\n... and " + (held.Count - 12) + " more" : "")
                + "\n\nOnce saved with SolidWorks " + running + ", an older SolidWorks cannot open the new file: those assemblies will get the last older revision, read-only.\n\n"
                + "Yes - take " + (held.Count == 1 ? "it" : "them") + " too (to be saved in SolidWorks " + running + ").\nNo - leave " + (held.Count == 1 ? "it" : "them") + " as " + (held.Count == 1 ? "it is" : "they are") + " (stays read-only, stays in the older SolidWorks format)" + (rows.Count > held.Count ? "; the rest is taken" : "") + ".",
                "Used by an older SolidWorks", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Cancel) return null;
            if (answer == DialogResult.Yes) leave.Clear();
            Log.Write("vault window: taking with SolidWorks " + running + ": the person chose " + answer + (leave.Count > 0 ? "; left as they are: " + string.Join(", ", leave) : ""));
            return leave;
        }

        static string LabelOf(VaultRow r, int rev)
        {
            foreach (var p in r.Revisions) if (p.Key == rev) return p.Value;
            return "revision " + rev;
        }

        /// <summary>An older revision is picked in the box and the document is being taken: going on from that
        /// revision is offered. It becomes the working copy; checked in, it is the newest revision, and the revisions
        /// made after it stay in the vault.</summary>
        /// <returns>true = go back to it, false = take the newest as always, null = the person cancelled</returns>
        bool? AskGoBackTo(VaultRef vault, Settings s, VaultRow r, int rev)
        {
            var record = r.CadFile == "" ? null : Vault.ReadItem(vault, r.Name);
            if (record == null) return false;
            string label = Vault.LabelAt(record, rev), running = RunningYear();
            // the newest file cannot be opened by this SolidWorks and the picked revision is the last one it can open:
            // that is the question asked for every such document, it is not asked twice
            if (SwFileVersion.IsNewer(YearAt(vault, record, Vault.I(record, "rev")), running) && rev == RevisionHere(vault, record, running)) return false;
            if (Vault.FileAtRevision(vault, record, "cad", rev) == "") throw new VaultException("\"" + r.Name + "\" had no SolidWorks file at " + label + ".");
            if (Vault.OlderCopyRevision(WorkDir(s), r.CadFile) == rev)
            {
                Log.Write("vault window: taking " + r.Name + ": the working folder holds " + label + ", opened on purpose - taken as it is");
                return true;
            }
            var answer = MessageBox.Show(Owner,
                label + " of " + r.Name + " is picked; the newest revision is " + r.Label + "."
                + "\n\nYes - go back to " + label + ": it becomes your working copy. Checked in, it is the newest revision (" + Vault.NextLabel(record, false) + "). What was changed after " + label + " is not in it - that stays in the vault as earlier revisions."
                + "\nNo - take the newest revision, " + r.Label + ", as always."
                + "\nCancel - do nothing.",
                "Go back to an older revision", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            Log.Write("vault window: taking " + r.Name + " with " + label + " picked (the newest is " + r.Label + "): the person chose " + answer);
            if (answer == DialogResult.Cancel) return null;
            if (answer != DialogResult.Yes) return false;
            string year = YearAt(vault, record, rev);
            if (SwFileVersion.IsNewer(year, running)) throw new VaultException(label + " of " + r.Name + " is saved in SolidWorks " + year + ": SolidWorks " + running + " cannot open it.");
            foreach (var path in CopyPaths(s, r))
                if (OpenDocOf(path) != null) throw new VaultException("Close " + Path.GetFileName(path) + " in SolidWorks first: going back replaces the file it is opened from.");
            return true;
        }

        /// <summary>The line of the description: which SolidWorks the newest file is saved in; when that is newer than
        /// the one running, also which revision this SolidWorks gets.</summary>
        string SavedInFact(VaultRow r)
        {
            if (r.CadFile == "" || _vault == null) return "";
            try
            {
                var record = Vault.ReadItem(_vault, r.Name);
                if (record == null) return "";
                int newest = Vault.I(record, "rev"), rev = PickedRevision(r);
                if (rev <= 0 || rev > newest) rev = newest;
                string year = YearAt(_vault, record, rev);
                if (rev == newest && r.CadYear == "") r.CadYear = year;
                if (year == "") return "";
                bool newer = SwFileVersion.IsNewer(year, _running);
                // an older revision is picked in the box: the line is about that one
                if (rev != newest)
                {
                    string line = Vault.LabelAt(record, rev) + ": saved in SolidWorks " + year + (newer ? " - newer than this SolidWorks " + _running : "");
                    string top = YearAt(_vault, record, newest);
                    if (SwFileVersion.IsNewer(top, _running)) line += "\nthe newest, " + Vault.LabelAt(record, newest) + ", is saved in SolidWorks " + top + ": this SolidWorks cannot open it";
                    return line;
                }
                string fact = "saved in SolidWorks " + year;
                if (!newer) return fact;
                fact += " - newer than this SolidWorks " + _running;
                int last = RevisionHere(_vault, record, _running);
                fact += last == 0 ? "\nno revision SolidWorks " + _running + " can open"
                    : "\nlast revision for SolidWorks " + _running + ": " + Vault.LabelAt(record, last) + "\nOpen shows it; Take ownership goes back to it";
                return fact;
            }
            catch (VaultException) { return ""; }
        }

        /// <summary>Before documents are taken with a SolidWorks older than their files: such a file cannot be opened
        /// here. Taking it means going back - the last revision this SolidWorks can open becomes the working copy and,
        /// checked in, the newest revision again; what was done in the newer SolidWorks stays in the vault as an
        /// earlier revision. The person is told which documents and decides. A document already gone back to and
        /// being worked on is not asked about again.</summary>
        /// <param name="back">filled with the documents to go back for: name and the revision to go back to</param>
        /// <returns>the names to leave as they are (not taken); null = the person cancelled, nothing is taken</returns>
        HashSet<string> AskGoBack(VaultRef vault, string work, IEnumerable<VaultRow> taking, Dictionary<string, int> back)
        {
            var leave = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string running = RunningYear();
            if (running == "") return leave;
            var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var lines = new List<string>();
            var none = new List<string>();
            foreach (var row in taking.Where(t => t.CadFile != ""))
            {
                var record = Vault.ReadItem(vault, row.Name);
                if (record == null) continue;
                int newest = Vault.I(record, "rev");
                string year = YearAt(vault, record, newest);
                if (!SwFileVersion.IsNewer(year, running)) continue;
                int rev = RevisionHere(vault, record, running);
                if (rev == 0) { none.Add(row.Name); leave.Add(row.Name); continue; }
                string copy = Path.Combine(work, row.CadFile);
                if (row.Mine && Vault.WorkRevision(work, row.CadFile) == rev && File.Exists(copy) && (File.GetAttributes(copy) & FileAttributes.ReadOnly) == 0) { back[row.Name] = rev; continue; }
                found[row.Name] = rev;
                string was = YearAt(vault, record, rev);
                lines.Add(row.Name + "   " + Vault.LabelAt(record, newest) + " (SolidWorks " + year + ")  ->  " + Vault.LabelAt(record, rev) + (was == "" ? "" : " (SolidWorks " + was + ")"));
            }
            if (none.Count > 0) Log.Write("vault window: taking with SolidWorks " + running + ": no revision for this release, left as they are: " + string.Join(", ", none));
            if (found.Count == 0) return leave;
            Log.Write("vault window: taking with SolidWorks " + running + ": saved in a newer SolidWorks: " + string.Join("; ", lines));
            var answer = MessageBox.Show(Owner,
                (found.Count == 1 ? "This document is" : "These " + found.Count + " documents are") + " saved in a newer SolidWorks than this one (" + running + "):\n\n" + string.Join("\n", lines.Take(12)) + (lines.Count > 12 ? "\n... and " + (lines.Count - 12) + " more" : "")
                + "\n\nYes - go back: the last revision SolidWorks " + running + " can open becomes your working copy. Checked in, it is the newest revision again. What was changed in the newer SolidWorks is not in it - that stays in the vault as an earlier revision."
                + "\nNo - leave " + (found.Count == 1 ? "it" : "them") + " as " + (found.Count == 1 ? "it is" : "they are") + " (not taken)."
                + "\nCancel - do nothing.",
                "Saved in a newer SolidWorks", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Cancel) return null;
            foreach (var f in found) { if (answer == DialogResult.Yes) back[f.Key] = f.Value; else leave.Add(f.Key); }
            Log.Write("vault window: taking with SolidWorks " + running + ": the person chose " + answer + (answer == DialogResult.Yes ? "; going back: " + string.Join(", ", found.Keys) : "; left as they are: " + string.Join(", ", found.Keys)));
            return leave;
        }

        /// <summary>The "open" for a SolidWorks older than the document's newest file: the newest revision this
        /// SolidWorks can open is put into the working folder, read-only, and what is inside the document comes the
        /// same way. The vault is not touched.</summary>
        List<VaultCopy> BringOlderFormat(VaultRef vault, string work, VaultRow r, string year, out string said)
        {
            var record = Vault.ReadItem(vault, r.Name);
            int rev = record == null ? 0 : RevisionHere(vault, record, year);
            if (rev == 0) throw new VaultException("\"" + r.Name + "\" has no revision that SolidWorks " + year + " can open: it was first saved in a newer SolidWorks.");
            string label = Vault.LabelAt(record, rev);
            var own = Vault.ShowOlderRevision(vault, r.Name, rev, work, User, new[] { "cad", "drw" }, true);
            var cad = own.FirstOrDefault(c => c.Kind == "cad");
            if (cad == null) throw new VaultException("\"" + r.Name + "\" has no revision that SolidWorks " + year + " can open: it was first saved in a newer SolidWorks.");
            if (cad.State == "kept") throw new VaultException("The working folder holds a changed copy of " + r.CadFile + " saved in a newer SolidWorks: SolidWorks " + year + " cannot open it. Check it in or release it with the newer SolidWorks first.");
            _broughtLabel = label;
            Log.Write("vault window: open of " + r.Name + " with SolidWorks " + year + ": the newest file is of a newer SolidWorks; " + label + " put into the working folder (" + string.Join(", ", own.Select(c => c.Kind + " " + c.State)) + ")");
            said = " The newest revision, " + r.Label + ", is saved in a newer SolidWorks: " + label + ", the last one SolidWorks " + year + " can open, is in the working folder instead (read-only, the vault is not changed)."
                + BringInside(vault, work, r, year, null, null);
            // the copy of the document itself first, as the callers expect
            return own.OrderBy(c => c.Kind == "cad" ? 0 : 1).ToList();
        }

        /// <summary>The SolidWorks release a file on the disk is saved in ("2016"); "" when SolidWorks cannot tell.
        /// What SolidWorks answered goes into the log, so an unexpected form of the answer can be seen there.</summary>
        string SavedIn(string path, bool say = true)
        {
            if (_sw == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            try
            {
                var answer = _sw.VersionHistory(path) as System.Collections.IEnumerable;
                var list = answer == null ? new List<string>() : answer.Cast<object>().Select(o => Convert.ToString(o)).ToList();
                string year = SwFileVersion.YearOf(list);
                if (say || year == "") Log.Write("vault: " + Path.GetFileName(path) + " is saved in SolidWorks " + (year == "" ? "(not understood)" : year) + "; version history ends with: " + string.Join(" | ", list.Skip(Math.Max(0, list.Count - 3))));
                return year;
            }
            catch (Exception ex) { Log.Write("vault: the version history of " + Path.GetFileName(path) + " could not be read: " + ex.Message); return ""; }
        }

        List<VaultCheckInDoc> ReadOpenDocument(VaultRef vault, IModelDoc2 model, string rootPath, string rootDrawing = null)
        {
            var nameOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { rootPath, Path.GetFileNameWithoutExtension(rootPath) } };
            var fileOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { rootPath, rootPath } };
            var kids = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            var asm = model as IAssemblyDoc;
            var comps = asm == null ? null : asm.GetComponents(false) as object[];
            if (comps != null)
            {
                var idOf = new Dictionary<string, string>();   // component name -> the id of its file (and configuration, for a library part)
                foreach (IComponent2 c in comps)
                {
                    try
                    {
                        if (c.GetSuppression() == (int)swComponentSuppressionState_e.swComponentSuppressed || c.IsEnvelope() || c.ExcludeFromBOM) continue;
                        string path = c.GetPathName() ?? "";
                        if (path == "") continue;
                        bool library = IsLibraryPath(path);
                        string id = library ? path + "|" + c.ReferencedConfiguration : path;
                        idOf[c.Name2] = id;
                        if (!nameOf.ContainsKey(id)) { nameOf[id] = library ? c.ReferencedConfiguration : Path.GetFileNameWithoutExtension(path); fileOf[id] = library ? "" : path; }
                    }
                    catch (Exception ex) { Log.Write("vault window: a component was skipped: " + ex.Message); }
                }
                foreach (IComponent2 c in comps)
                {
                    string id;
                    if (!idOf.TryGetValue(c.Name2, out id)) continue;
                    var parent = c.GetParent() as IComponent2;
                    string parentId = rootPath;
                    if (parent != null && !idOf.TryGetValue(parent.Name2, out parentId)) continue;   // inside something left out
                    if (!kids.ContainsKey(parentId)) kids[parentId] = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    double n;
                    kids[parentId].TryGetValue(id, out n);
                    kids[parentId][id] = n + 1;
                }
            }
            var docs = new List<VaultCheckInDoc>();
            string work = WorkDir(Settings.Load());
            foreach (var id in nameOf.Keys)
            {
                string name = nameOf[id], cad = fileOf[id];
                bool isAsm = kids.ContainsKey(id);
                string drawing = "";
                if (cad != "") { string d = Path.ChangeExtension(cad, ".SLDDRW"); if (File.Exists(d)) drawing = d; }
                if (rootDrawing != null && string.Equals(id, rootPath, StringComparison.OrdinalIgnoreCase)) drawing = rootDrawing;
                var item = new Dictionary<string, object> { { "kind", isAsm ? "assembly" : cad == "" ? "purchased" : "other" }, { "name", name } };
                var number = Regex.Match(name, @"^(\d{3,})-");
                if (number.Success) item["number"] = number.Groups[1].Value;
                var entry = new VaultEntry { Name = name, Item = item, Source = new Dictionary<string, object> { { "cad", "solidworks" }, { "file", Path.GetFileName(cad == "" ? id.Split('|')[0] : cad) } } };
                if (cad != "") { entry.Files["cad"] = cad; entry.Source["path"] = cad; }
                else if (id.Contains("|")) { entry.Source["path"] = id.Split('|')[0]; entry.Source["config"] = name; }   // a library part: where its picture can be had
                if (drawing != "") entry.Files["drw"] = drawing;
                if (isAsm) foreach (var k in kids[id]) entry.Children.Add(new KeyValuePair<string, double>(nameOf[k.Key], k.Value));
                var doc = new VaultCheckInDoc { Name = name, CadPath = cad, DrawingPath = drawing, IsAssembly = isAsm, Entry = entry };
                bool chosenOlder = false;
                var record = Vault.ReadItem(vault, name);
                var sent = Vault.SentExports(vault, work, name);
                if (record == null) { doc.State = "new"; doc.Says = (cad == "" ? "new (a library part, no file of its own)" : "new - goes into the vault as A-01" + (drawing != "" ? ", with its drawing" : "")) + SentSaid(sent); }
                else
                {
                    doc.Revision = Vault.LabelAt(record, Vault.I(record, "rev"));
                    // the data the vault already has stays (material, mass... come with Send to RouteFab); files and structure are what a check-in brings
                    entry.Item = Vault.D(record["item"]);
                    string owner = Vault.OwnerOf(vault, name);
                    bool sameCad = cad == "" || Vault.HasSameFile(record, "cad", cad);
                    bool sameDrawing = drawing == "" || Vault.HasSameFile(record, "drw", drawing);
                    bool sameKids = !isAsm || SameChildren(record, entry.Children);
                    if (owner != "" && owner != User) { doc.State = "theirs"; doc.Says = "owned by " + owner + " - left as it is"; }
                    else if (sameCad && sameDrawing && sameKids && sent.Count == 0) { doc.State = owner == User ? "release" : "same"; doc.Says = owner == User ? "no changes - only the ownership is given back" : "no changes"; }
                    else if (!Vault.AccessOf(vault, User, Vault.S(record, "project")).CanWrite) { doc.State = "denied"; doc.Says = "changed, but you may not write to its project"; }
                    else { doc.State = "changed"; doc.Says = "next revision " + Vault.NextLabel(record, false) + SentSaid(sent) + (owner == "" ? " (ownership is taken for you)" : ""); }
                    // the open file is the copy of the working folder, and that copy is of an older revision
                    if (doc.State == "changed" && cad != "" && string.Equals(Path.GetFullPath(cad), Path.GetFullPath(Path.Combine(work, Path.GetFileName(cad))), StringComparison.OrdinalIgnoreCase))
                    {
                        string stand = Vault.CopyStand(vault, name, "cad", work);
                        if (stand == "older")
                        {
                            chosenOlder = true;
                            doc.Says = "goes back to " + Vault.LabelAt(record, Vault.OlderCopyRevision(work, Path.GetFileName(cad))) + ": next revision " + Vault.NextLabel(record, false) + "; " + doc.Revision + " stays in the vault" + SentSaid(sent) + (owner == "" ? " (ownership is taken for you)" : "");
                        }
                        else if (stand == "stale")
                        {
                            doc.State = "denied";
                            doc.Says = "this copy is of an older revision than the vault holds (" + doc.Revision + ") and was not opened as one - left as it is. To make it the newest again, open that revision from the vault first.";
                        }
                    }
                }
                // Which SolidWorks release the file is saved in - kept with the revision. Asked only for documents that go
                // into the vault now; a file the vault already has keeps the release recorded for it.
                if (cad != "" && (doc.State == "new" || doc.State == "changed"))
                {
                    string had = record == null ? "" : YearAt(vault, record, Vault.I(record, "rev"));   // what the vault recorded; when it was not told, its file is asked
                    string year = record != null && had != "" && Vault.HasSameFile(record, "cad", cad) ? had : SavedIn(cad);
                    bool goesBack = record != null && SwFileVersion.IsNewer(had, year);
                    if (goesBack && !SwFileVersion.OlderFileGoesIn(had, year, chosenOlder || Vault.OwnerOf(vault, name) == User))
                    {
                        // an older revision nobody took to go back to is not work to check in: it would put the old file over the newer one
                        doc.State = "denied";
                        doc.Says = "the vault holds it in SolidWorks " + had + "; this file is SolidWorks " + year + " (an older revision) - left as it is. To go back to it, take ownership first.";
                    }
                    else if (year != "")
                    {
                        entry.CadVersion = year;
                        entry.Source["cadVersion"] = year;
                        doc.Says += goesBack
                            ? "; SolidWorks " + year + " - goes back from SolidWorks " + had + " (" + doc.Revision + " stays in the vault)"
                            : "; SolidWorks " + year + (had != "" && had != year ? " (the vault has SolidWorks " + had + ")" : "");
                    }
                }
                docs.Add(doc);
            }
            return docs.OrderBy(d => d.State == "new" ? 0 : d.State == "changed" ? 1 : 2).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static bool SameChildren(Dictionary<string, object> record, List<KeyValuePair<string, double>> now)
        {
            var have = Vault.A(record, "children").ToDictionary(c => Vault.S(Vault.D(c), "key"), c => Vault.N(Vault.D(c), "qty"));
            var want = new Dictionary<string, double>();
            foreach (var c in now) { double n; want.TryGetValue(Vault.KeyOf(c.Key), out n); want[Vault.KeyOf(c.Key)] = n + c.Value; }
            return have.Count == want.Count && have.All(h => want.ContainsKey(h.Key) && Math.Abs(want[h.Key] - h.Value) < 1e-9);
        }
    }
}
