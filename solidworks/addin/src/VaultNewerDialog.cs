// The window "Open" shows when the working folder holds files that are newer than the vault's: the vault is the older
// one, so nothing is replaced without a word from the person. Each file is listed with both dates; a ticked file is
// overwritten by the vault's (no copy of it is kept), an unticked one is opened as it is.
// A check-in shows the same list for the DXF / PDF / STEP of the working folder that are newer than the vault's: a
// ticked file goes into the vault as the next revision, an unticked one is not taken.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RouteFab.SolidWorks
{
    public sealed class VaultNewerDialog : Form
    {
        readonly ListView _list = new ListView { View = View.Details, FullRowSelect = true, CheckBoxes = true, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };

        /// <summary>File names the vault's file replaces (ticked).</summary>
        public List<string> Replace { get { return Rows(true); } }
        /// <summary>File names that stay as they are (not ticked).</summary>
        public List<string> Keep { get { return Rows(false); } }
        /// <summary>File names that are ticked, whatever the tick stands for (replace on open, take at a check-in).</summary>
        public List<string> Ticked { get { return Rows(true); } }
        internal int RowCount { get { return _list.Items.Count; } }
        internal string RowText(int i) { return string.Join(" | ", _list.Items[i].SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)); }
        internal void TickAll(bool yes) { foreach (ListViewItem i in _list.Items) i.Checked = yes; }

        List<string> Rows(bool ticked) { return _list.Items.Cast<ListViewItem>().Where(i => i.Checked == ticked).Select(i => ((VaultNewer)i.Tag).File).ToList(); }
        static string When(DateTime utc) { return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"); }

        /// <param name="checkIn">true = asked at a check-in (a tick takes the file into the vault); false = asked on open (a tick lets the vault's file replace it)</param>
        public VaultNewerDialog(string workDir, IEnumerable<VaultNewer> files, bool checkIn = false)
        {
            Text = checkIn ? "Newer DXF / PDF / STEP in the working folder" : "The vault is older than the working folder";
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-newer");   // it opens where it was left
            MinimizeBox = false; ShowInTaskbar = false;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(780, 380);
            MinimumSize = new Size(560, 300);
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;

            _list.Columns.Add(checkIn ? "File - tick to check in" : "File - tick to replace", 270); _list.Columns.Add("Working folder", 120); _list.Columns.Add("Vault", 160); _list.Columns.Add("What it is", 200);
            foreach (var f in files.OrderBy(x => x.File, StringComparer.OrdinalIgnoreCase))
            {
                string what = checkIn ? (f.Known ? "a copy from the vault, changed here" : "was here, not from the vault")
                    : f.Mine ? "your unfinished work" : f.Known ? "changed without ownership" : "was here, not from the vault";
                _list.Items.Add(new ListViewItem(new[] { f.File, When(f.WorkAt), f.Label + ", " + When(f.VaultAt), what }) { Tag = f, ToolTipText = f.Path });
            }

            var top = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, Padding = new Padding(8, 8, 8, 0) };
            top.Controls.Add(new Label { Text = checkIn ? "These DXF / PDF / STEP files of the working folder are newer than the vault's:" : "These files of the working folder are newer than the vault's:", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 0, 3, 2) }, 0, 0);
            top.Controls.Add(new Label { Text = "Working folder: " + workDir + (checkIn
                ? "\nTick a file to check it in as the next revision. A file left unticked is not taken: the vault keeps its own."
                : "\nTick a file to replace it with the vault's. A file left unticked is opened as it is."), AutoSize = true, MaximumSize = new Size(740, 0), Margin = new Padding(3, 2, 3, 6) }, 0, 1);
            var note = new Label { Text = checkIn ? "An unticked file stays in the working folder as it is. Nothing is deleted or overwritten." : "A ticked file is overwritten by the vault's file. No copy of it is kept.", AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(11, 6, 8, 0) };
            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            var ok = new Button { Text = checkIn ? "Check in" : "Open", DialogResult = DialogResult.OK, Width = 110 };
            var all = new Button { Text = "Tick all", Width = 90 };
            all.Click += (o, e) => TickAll(_list.Items.Cast<ListViewItem>().Any(i => !i.Checked));
            bar.Controls.Add(cancel); bar.Controls.Add(ok); bar.Controls.Add(all);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 0) };
            body.Controls.Add(_list);
            Controls.Add(body); Controls.Add(note); Controls.Add(bar); Controls.Add(top);
            AcceptButton = ok; CancelButton = cancel;
            Shown += (o, e) => _list.Focus();
        }
    }
}
