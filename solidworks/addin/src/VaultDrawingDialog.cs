// The window that asks which document of the vault a drawing belongs to. It is shown by "Check in active document..."
// when the active document is a drawing: a drawing made after its part went into the vault, or one saved under another
// name or in another folder, cannot be found by the usual rule (<name>.SLDDRW next to the model), so the person says it.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RouteFab.SolidWorks
{
    public sealed class VaultDrawingDialog : Form
    {
        readonly ListView _list = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
        readonly TextBox _find = new TextBox { Dock = DockStyle.Fill };
        readonly TextBox _note = new TextBox { Dock = DockStyle.Fill };
        readonly CheckBox _keep = new CheckBox { Text = "Keep ownership after the check-in", AutoSize = true };
        readonly Label _hint = new Label { AutoSize = true, MaximumSize = new Size(680, 0), Margin = new Padding(3, 2, 3, 6) };
        readonly Button _ok = new Button { Text = "Check in", Width = 110 };
        readonly List<VaultRow> _docs;
        readonly string _user, _guess;
        bool _keepTouched;

        /// <summary>The document the drawing goes to ("" while nothing that can take it is picked).</summary>
        public string PickedName { get { var r = PickedRow(); return r != null && Refusal(r) == "" ? r.Name : ""; } }
        public string Note { get { return _note.Text.Trim(); } }
        public bool Keep { get { return _keep.Checked; } }
        internal string Hint { get { return _hint.Text; } }
        internal int RowCount { get { return _list.Items.Count; } }

        VaultRow PickedRow() { return _list.SelectedItems.Count == 0 ? null : (VaultRow)_list.SelectedItems[0].Tag; }

        /// <summary>Why this document cannot take a drawing from this person ("" = it can).</summary>
        string Refusal(VaultRow r)
        {
            if (r.Owner != "" && r.Owner != _user) return "owned by " + r.Owner + " - left as it is";
            if (r.Access != "write") return "read only for you";
            return "";
        }

        /// <param name="docs">every document of the vault this person sees</param>
        /// <param name="guess">the document offered first ("" = none)</param>
        public VaultDrawingDialog(string drawingFile, IEnumerable<VaultRow> docs, string guess, string hint, string user)
        {
            _user = user; _guess = guess ?? "";
            // the offered document first, the rest by name
            _docs = docs.OrderBy(d => string.Equals(d.Name, _guess, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Text = "Check in the drawing - " + drawingFile;
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-drawing");   // it opens where it was left
            MinimizeBox = false; ShowInTaskbar = false;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(760, 500);
            MinimumSize = new Size(520, 340);
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;

            _list.Columns.Add("Document", 290); _list.Columns.Add("Revision", 62); _list.Columns.Add("Project", 150); _list.Columns.Add("What happens", 215);
            _list.SmallImageList = VaultUi.Icons;
            _hint.Text = hint;

            var top = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding(8, 8, 8, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var title = new Label { Text = "The drawing " + drawingFile + " becomes the drawing of:", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 0, 3, 2) };
            top.Controls.Add(title, 0, 0); top.SetColumnSpan(title, 2);
            top.Controls.Add(_hint, 0, 1); top.SetColumnSpan(_hint, 2);
            top.Controls.Add(new Label { Text = "Find:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, 2);
            top.Controls.Add(_find, 1, 2);

            var grid = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, AutoSize = true, Padding = new Padding(8, 6, 8, 0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.Controls.Add(new Label { Text = "What changed:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, 0);
            grid.Controls.Add(_note, 1, 0);
            grid.Controls.Add(_keep, 1, 1);
            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            bar.Controls.Add(cancel); bar.Controls.Add(_ok);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 0) };
            body.Controls.Add(_list);
            Controls.Add(body); Controls.Add(grid); Controls.Add(bar); Controls.Add(top);
            AcceptButton = _ok; CancelButton = cancel;

            _find.TextChanged += (o, e) => Filter(_find.Text);
            _keep.Click += (o, e) => { _keepTouched = true; };
            _list.SelectedIndexChanged += (o, e) => Picked();
            _list.DoubleClick += (o, e) => { if (PickedName != "") DialogResult = DialogResult.OK; };
            _ok.Click += (o, e) => { if (PickedName != "") DialogResult = DialogResult.OK; };
            Filter("");
            Shown += (o, e) => { _list.Focus(); if (_list.SelectedItems.Count > 0) _list.SelectedItems[0].EnsureVisible(); };
        }

        /// <summary>Shows the documents whose name, number, description or project holds the text; the picked one stays
        /// picked while it is still shown.</summary>
        internal void Filter(string text)
        {
            text = (text ?? "").Trim();
            var before = PickedRow();
            string keep = before != null ? before.Name : _guess;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var d in _docs)
            {
                if (text != "" && !new[] { d.Name, d.Number, d.Description, d.Project }.Any(v => (v ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                string no = Refusal(d);
                string says = no != "" ? no : d.DrwFile != "" ? "replaces its drawing - new revision" : "gets this drawing - new revision";
                var row = new ListViewItem(new[] { d.CadFile != "" ? d.CadFile : d.Name, d.Label, d.Project, says })
                {
                    Tag = d, ImageKey = d.Kind == "assembly" ? "asm" : "part",
                    ToolTipText = d.Description != "" ? d.Description : d.Name,
                };
                if (no != "") row.ForeColor = SystemColors.GrayText;
                _list.Items.Add(row);
                if (string.Equals(d.Name, keep, StringComparison.OrdinalIgnoreCase)) row.Selected = true;
            }
            _list.EndUpdate();
            if (_list.SelectedItems.Count > 0) _list.SelectedItems[0].EnsureVisible();
            Picked();
        }

        void Picked()
        {
            var r = PickedRow();
            _ok.Enabled = r != null && Refusal(r) == "";
            // an owner usually goes on working, so the document stays theirs unless they say otherwise
            if (!_keepTouched) _keep.Checked = r != null && r.Mine;
        }
    }
}
