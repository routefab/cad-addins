// "Document Information" of the vault, laid out the way SolidWorks Workgroup PDM had it: the document and a revision
// at the top, then tabs - Info, Properties, History/Notes, References (what it is made of), Where Used, Files,
// Preview Picture - and "Output To File..." that writes the list of the open tab into a text file.
//
// Every tab is a plain list with columns; a click on a column heading sorts by it. The revision picked at the top
// changes what "Files" and "Preview Picture" show (the files as they were at that revision); the other tabs describe
// the document as it is now, because the vault keeps one set of data per document, not one per revision.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RouteFab.SolidWorks
{
    public sealed class VaultInfoForm : Form
    {
        readonly VaultRef _vault;
        readonly VaultRow _r;
        readonly Dictionary<string, object> _record;
        readonly ComboBox _revision = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        readonly ListView _info = Columns("Field:150", "Value:470");
        readonly ListView _props = Columns("Property:200", "Value:420");
        readonly ListView _history = Columns("Revision:70", "Date:115", "By:160", "Saved in:110", "Changed:110", "Note:230");
        readonly Func<int, string> _releaseOf;   // the release of the vault's SolidWorks file of a revision, where the vault was not told; may be null
        readonly ListView _notes = Columns("Date:115", "By:160", "Note:410");
        readonly ListView _refs = Columns("Document:210", "Number:70", "Description:130", "Revision:65", "Project:120", "Quantity:60");
        readonly ListView _used = Columns("Document:210", "Number:70", "Description:130", "Latest Rev Used In:110", "Project:120", "Quantity:60");
        readonly ListView _files = Columns("Kind:140", "File:260", "Changed in:80", "Size:80");
        readonly PictureBox _picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
        readonly Label _noPicture = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, Visible = false };
        readonly Button _output = new Button { Text = "Output To File...", Width = 120 };

        static readonly Dictionary<string, string> KindText = new Dictionary<string, string>
            { { "assembly", "assembly" }, { "sheet", "sheet part" }, { "profile", "profile" }, { "purchased", "purchased" }, { "machined", "machined" }, { "other", "part" } };
        static readonly Dictionary<string, string> FileText = new Dictionary<string, string>
            { { "cad", "SolidWorks file" }, { "drw", "SolidWorks drawing" }, { "step", "STEP model" }, { "dxf", "Flat pattern (DXF)" }, { "pdf", "Drawing (PDF)" }, { "f3d", "Fusion archive" } };

        public VaultInfoForm(VaultRef vault, VaultRow r, IDictionary<string, VaultRow> rows, string accessWhy, Func<int, string> releaseOf = null)
        {
            _vault = vault; _r = r; _releaseOf = releaseOf;
            _record = Vault.ReadItem(vault, r.Name) ?? new Dictionary<string, object>();
            Text = "Document Information";
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-info");   // it opens where it was left
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false; ShowInTaskbar = false;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(760, 540);
            MinimumSize = new Size(520, 360);
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;

            // the document and the revision that is looked at
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 2, Padding = new Padding(4, 4, 4, 6) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var icon = new PictureBox { Size = new Size(18, 18), SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(8, 4, 4, 6) };
            try { icon.Image = VaultUi.Icons.Images[VaultUi.IconOf(r)]; } catch { }
            top.Controls.Add(icon, 0, 0);
            var name = new Label { Text = r.CadFile != "" ? r.CadFile : r.Name, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 5, 3, 6) };
            top.Controls.Add(name, 1, 0);
            top.SetColumnSpan(name, 2);
            top.Controls.Add(new Label { Text = "Revision:", AutoSize = true, Margin = new Padding(8, 6, 3, 3) }, 0, 1);
            top.Controls.Add(_revision, 1, 1);
            foreach (var rev in r.Revisions) _revision.Items.Add(rev.Value + (rev.Key == r.Rev ? "  (Latest)" : ""));
            if (_revision.Items.Count > 0) _revision.SelectedIndex = 0;

            Tab("Info", _info);
            Tab("Properties", _props);
            var both = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            both.Panel1.Controls.Add(_history);
            both.Panel2.Controls.Add(_notes);
            Tab("History/Notes", both);
            Tab("References", _refs);
            Tab("Where Used", _used);
            Tab("Files", _files);
            var view = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            view.Controls.Add(_picture); view.Controls.Add(_noPicture);
            Tab("Preview Picture", view);

            var box = new GroupBox { Text = "Document information for selected revision", Dock = DockStyle.Fill, Padding = new Padding(8) };
            box.Controls.Add(_tabs);
            box.Controls.Add(top);
            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Width = 90 };
            bar.Controls.Add(_output);
            bar.Controls.Add(close);
            var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 8, 10, 0) };
            frame.Controls.Add(box);
            Controls.Add(frame);
            Controls.Add(bar);
            CancelButton = close; AcceptButton = close;

            FillInfo(rows, accessWhy);
            FillProperties();
            FillHistory();
            FillReferences(rows);
            FillAtRevision();
            _revision.SelectedIndexChanged += (o, e) => FillAtRevision();
            _tabs.SelectedIndexChanged += (o, e) => _output.Enabled = OpenList() != null;
            _output.Click += (o, e) => Output();
            Shown += (o, e) => { both.SplitterDistance = Math.Max(60, both.Height * 2 / 3); close.Focus(); };
        }

        // ---------------- the lists ----------------
        static ListView Columns(params string[] columns)
        {
            var l = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
            foreach (var c in columns) { var p = c.Split(':'); l.Columns.Add(p[0], int.Parse(p[1])); }
            l.ColumnClick += (o, e) =>
            {
                // a click on a heading sorts by that column; a second click turns the order round
                var now = l.ListViewItemSorter as ByColumn;
                l.ListViewItemSorter = new ByColumn(e.Column, now != null && now.Column == e.Column && !now.Down);
            };
            return l;
        }
        sealed class ByColumn : IComparer
        {
            public readonly int Column; public readonly bool Down;
            public ByColumn(int column, bool down) { Column = column; Down = down; }
            public int Compare(object a, object b)
            {
                string x = Cell((ListViewItem)a, Column), y = Cell((ListViewItem)b, Column);
                double n, m;
                int c = double.TryParse(x, NumberStyles.Any, CultureInfo.InvariantCulture, out n) && double.TryParse(y, NumberStyles.Any, CultureInfo.InvariantCulture, out m) ? n.CompareTo(m) : string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase);
                return Down ? -c : c;
            }
        }
        static string Cell(ListViewItem item, int column) { return column < item.SubItems.Count ? item.SubItems[column].Text : ""; }
        static void Row(ListView l, params string[] cells) { l.Items.Add(new ListViewItem(cells)); }
        void Tab(string title, Control inside)
        {
            var page = new TabPage(title) { Padding = new Padding(4), UseVisualStyleBackColor = true };
            page.Controls.Add(inside);
            _tabs.TabPages.Add(page);
        }

        static string When(string iso) { string s = (iso ?? "").Replace("T", " "); return s.Length > 16 ? s.Substring(0, 16) : s; }
        static string Number(double n) { return n.ToString("0.###", CultureInfo.InvariantCulture); }
        static string Bytes(long bytes) { return bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB" : (bytes / 1048576.0).ToString("0.##", CultureInfo.InvariantCulture) + " MB"; }
        Dictionary<string, object> Part(string key) { object v; return _record.TryGetValue(key, out v) ? Vault.D(v) : null; }
        int PickedRev { get { return _revision.SelectedIndex >= 0 && _revision.SelectedIndex < _r.Revisions.Count ? _r.Revisions[_revision.SelectedIndex].Key : _r.Rev; } }

        void FillInfo(IDictionary<string, VaultRow> rows, string accessWhy)
        {
            var r = _r;
            var history = Vault.A(_record, "history");
            var first = history.Count > 0 ? Vault.D(history[0]) : null;
            var last = history.Count > 0 ? Vault.D(history[history.Count - 1]) : null;
            var source = Part("source");
            Row(_info, "Document", r.Name);
            Row(_info, "SolidWorks file", r.CadFile != "" ? r.CadFile : "(none in the vault)");
            if (r.DrwFile != "") Row(_info, "Drawing", r.DrwFile + "   <" + r.DrwLabel + ">");
            Row(_info, "Kind", KindText.ContainsKey(r.Kind) ? KindText[r.Kind] : r.Kind);
            Row(_info, "Number", r.Number);
            Row(_info, "Description", r.Description);
            Row(_info, "Latest revision", r.Label + "   (" + r.Revisions.Count + (r.Revisions.Count == 1 ? " revision)" : " revisions)"));
            Row(_info, "Project", r.Project == "" ? VaultUi.NoProject : r.Project);
            Row(_info, "Owner", r.Owner == "" ? "nobody" : r.Owner + (r.OwnerSince == "" ? "" : "   since " + When(r.OwnerSince)));
            Row(_info, "Your access", r.Access + "   (" + accessWhy + ")");
            if (first != null) Row(_info, "Put into the vault", When(Vault.S(first, "at")) + "   by " + Vault.S(first, "by"));
            if (last != null) Row(_info, "Last changed", When(Vault.S(last, "at")) + "   by " + Vault.S(last, "by"));
            Row(_info, "Files", string.Join(", ", r.Files.Select(k => FileText.ContainsKey(k) ? FileText[k] : k)));
            // The release the SolidWorks file is saved in, when it is known; else the program the document came from.
            string saved = ReleaseText(r.Rev);
            if (saved != "") Row(_info, "Saved in", saved);
            if (source != null)
            {
                string made = saved != "" ? "" : SwFileVersion.Label(Vault.S(source, "cad"), Vault.S(source, "cadVersion"));
                if (made != "") Row(_info, "Made with", made);
                if (r.CadFile == "" && Vault.S(source, "file") != "") Row(_info, "Library file", Vault.S(source, "file"));
                if (Vault.S(source, "config") != "") Row(_info, "Configuration", Vault.S(source, "config"));
            }
            Row(_info, "Made of", r.Children.Count == 0 ? "nothing (a single part)" : r.Children.Count + (r.Children.Count == 1 ? " document" : " documents"));
            Row(_info, "Used in", rows.Values.Count(p => p.Children.Any(c => c.Key == r.Key)) + " assemblies of the vault");
            if (r.Work == "modified") Row(_info, "Your copy", "changed and not checked in");
            else if (r.Work == "outdated") Row(_info, "Your copy", "older than the vault");
        }

        // What the CAD program sent with the document: material, mass, size, sheet data, and the custom properties.
        void FillProperties()
        {
            var item = Part("item");
            if (item == null) return;
            var flat = new List<KeyValuePair<string, string>>();
            foreach (var kv in item) if (kv.Key != "properties") Flatten(kv.Key, kv.Value, flat);
            object custom;
            if (item.TryGetValue("properties", out custom) && Vault.D(custom) != null) foreach (var kv in Vault.D(custom)) Flatten(kv.Key, kv.Value, flat);
            foreach (var kv in flat) Row(_props, kv.Key, kv.Value);
        }
        static void Flatten(string name, object value, List<KeyValuePair<string, string>> into)
        {
            var d = value as Dictionary<string, object>;
            if (d != null) { foreach (var kv in d) Flatten(name + "." + kv.Key, kv.Value, into); return; }
            var list = value as IEnumerable;
            if (list != null && !(value is string))
            {
                var parts = list.Cast<object>().ToList();
                if (parts.Any(p => p is Dictionary<string, object>)) { for (int i = 0; i < parts.Count; i++) Flatten(name + "[" + (i + 1) + "]", parts[i], into); return; }
                into.Add(new KeyValuePair<string, string>(name, string.Join(" x ", parts.Select(One))));
                return;
            }
            into.Add(new KeyValuePair<string, string>(name, One(value)));
        }
        static string One(object value)
        {
            if (value == null) return "";
            if (value is bool) return (bool)value ? "yes" : "no";
            if (value is double || value is float || value is decimal) return Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("0.######", CultureInfo.InvariantCulture);
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        /// <summary>"SolidWorks 2016": the release the SolidWorks file of a revision is saved in - what the vault
        /// recorded, else what the caller finds out about the vault's file; "" when it is not known.</summary>
        string ReleaseText(int rev)
        {
            if (_r.CadFile == "") return "";
            string year = SwFileVersion.EffectiveYear(_record, rev);
            if (year == "" && _releaseOf != null) { try { year = _releaseOf(rev) ?? ""; } catch { year = ""; } }
            return year == "" ? "" : SwFileVersion.Label("solidworks", year);
        }

        void FillHistory()
        {
            foreach (var h in Vault.A(_record, "history").AsEnumerable().Reverse())
            {
                var e = Vault.D(h);
                Row(_history, Vault.LabelAt(_record, Vault.I(e, "rev")), When(Vault.S(e, "at")), Vault.S(e, "by"), ReleaseText(Vault.I(e, "rev")),
                    string.Join(", ", Vault.A(e, "changed").Select(c => Convert.ToString(c))), Vault.S(e, "note"));
            }
            foreach (var n in Vault.A(_record, "notes").AsEnumerable().Reverse())
            {
                var e = Vault.D(n);
                Row(_notes, When(Vault.S(e, "at")), Vault.S(e, "by"), Vault.S(e, "text"));
            }
        }

        void FillReferences(IDictionary<string, VaultRow> rows)
        {
            foreach (var c in _r.Children)
            {
                VaultRow child;
                if (rows.TryGetValue(c.Key, out child)) Row(_refs, child.CadFile != "" ? child.CadFile : child.Name, child.Number, child.Description, child.Label, child.Project == "" ? VaultUi.NoProject : child.Project, Number(c.Value));
                else Row(_refs, _r.ChildNames.ContainsKey(c.Key) ? _r.ChildNames[c.Key] : c.Key, "", "(not in the vault, or not open to you)", "", "", Number(c.Value));
            }
            foreach (var p in rows.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                double qty = p.Children.Where(c => c.Key == _r.Key).Sum(c => c.Value);
                if (qty > 0) Row(_used, p.CadFile != "" ? p.CadFile : p.Name, p.Number, p.Description, p.Label, p.Project == "" ? VaultUi.NoProject : p.Project, Number(qty));
            }
        }

        /// <summary>The files and the picture as they were at the revision picked at the top.</summary>
        void FillAtRevision()
        {
            int rev = PickedRev;
            _files.Items.Clear();
            foreach (string kind in Vault.FileKinds)
            {
                string path = "";
                try { path = Vault.FileAtRevision(_vault, _record, kind, rev); } catch { }
                if (path == "") continue;
                int at;
                string dir = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
                string label = dir.Length > 1 && int.TryParse(dir.Substring(1), out at) ? Vault.LabelAt(_record, at) : "";
                Row(_files, FileText.ContainsKey(kind) ? FileText[kind] : kind, Path.GetFileName(path), label, Bytes(new FileInfo(path).Length));
            }
            Bitmap picture = null;
            try { picture = VaultUi.Thumbnail(Vault.PictureFile(_vault, _record, rev, false), 512); } catch { }
            var old = _picture.Image;
            _picture.Image = picture;
            if (old != null) old.Dispose();
            _picture.Visible = picture != null;
            _noPicture.Visible = picture == null;
            _noPicture.Text = _r.CadFile == "" && _r.DrwFile == "" ? "No picture: the vault has no SolidWorks file of this document." : "Windows has no picture of this file.";
        }

        // ---------------- Output To File ----------------
        /// <summary>The list (or the two lists) of the open tab; null for the picture.</summary>
        List<ListView> OpenList()
        {
            var page = _tabs.SelectedTab;
            if (page == null) return null;
            var found = new List<ListView>();
            var todo = new Queue<Control>(page.Controls.Cast<Control>());
            while (todo.Count > 0) { var c = todo.Dequeue(); if (c is ListView) found.Add((ListView)c); foreach (Control d in c.Controls) todo.Enqueue(d); }
            if (found.Contains(_history)) found = new List<ListView> { _history, _notes };
            return found.Count == 0 ? null : found;
        }

        /// <summary>The open tab as text: a heading, then the columns separated by tabs, the way a spreadsheet reads them.</summary>
        internal string TabText()
        {
            var lists = OpenList();
            if (lists == null) return "";
            var text = new StringBuilder();
            text.AppendLine(_r.Name + "   " + _revision.Text.Trim() + "   -   " + _tabs.SelectedTab.Text);
            foreach (var l in lists)
            {
                text.AppendLine();
                text.AppendLine(string.Join("\t", l.Columns.Cast<ColumnHeader>().Select(c => c.Text)));
                foreach (ListViewItem item in l.Items) text.AppendLine(string.Join("\t", Enumerable.Range(0, l.Columns.Count).Select(i => Cell(item, i).Replace("\t", " ").Replace("\r", " ").Replace("\n", " "))));
            }
            return text.ToString();
        }

        void Output()
        {
            string text = TabText();
            if (text == "") return;
            using (var ask = new SaveFileDialog { Title = "Output To File", Filter = "Text, columns separated by tabs (*.txt)|*.txt", FileName = Vault.DirOf(_r.Name) + " - " + _tabs.SelectedTab.Text.Replace("/", " and ") + ".txt", OverwritePrompt = true })
            {
                if (ask.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(ask.FileName, text, new UTF8Encoding(true)); }
                catch (Exception ex) { MessageBox.Show(this, "The file could not be written: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _picture.Image != null) { _picture.Image.Dispose(); _picture.Image = null; }
            base.Dispose(disposing);
        }

        /// <summary>For the window check: the tabs by name, each with how many rows its lists hold.</summary>
        internal IEnumerable<KeyValuePair<string, int>> TabRows()
        {
            foreach (TabPage page in _tabs.TabPages)
            {
                _tabs.SelectedTab = page;
                var lists = OpenList();
                yield return new KeyValuePair<string, int>(page.Text, lists == null ? (_picture.Image != null ? 1 : 0) : lists.Sum(l => l.Items.Count));
            }
        }
        internal TabControl Tabs { get { return _tabs; } }
    }
}
