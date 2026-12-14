// RouteFab Odoo Connector - BOM picker: search Odoo bills of materials, tick them, "Nest in RouteFab".
// Same flow as the Odoo module's "Nest in RouteFab" button, for Odoo Enterprise / Online (no module needed):
// the RouteFab server plays the module's role, the browser does the nesting and "Save to Odoo".
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using RouteFab.SolidWorks;

namespace RouteFab.Connector
{
    public class MainForm : Form
    {
        Settings _s;
        OdooClient _odoo;
        RouteFabClient _lc;
        readonly TextBox _search = new TextBox { Width = 260 };
        readonly Button _btnSearch = new Button { Text = "Search", Width = 80 };
        readonly Button _btnSettings = new Button { Text = "Settings...", Width = 90 };
        readonly Button _btnVault = new Button { Text = "Vault administration...", Width = 150 };
        readonly TabPage _vaultPage = new TabPage("Vault documents");
        readonly string _vaultDir, _workDir;
        VaultFilesPanel _vaultView;
        readonly Button _btnNest = new Button { Text = "Nest in RouteFab", Width = 150, Height = 32 };
        readonly CheckBox _template = new CheckBox { Text = "Template only (new products are copies of it)", AutoSize = true, Checked = true };
        readonly ListView _list = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
        readonly Label _odooLbl = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(12, 8, 3, 3) };
        readonly LinkLabel _updateLink = new LinkLabel { AutoSize = true, Visible = false, Margin = new Padding(16, 8, 3, 3) };
        List<BomInfo> _boms = new List<BomInfo>();
        const int PdfCol = 6;
        bool _pdfBusy;

        /// <param name="vaultDir">a vault other than the one in the settings (the window check uses a copy); null = the settings</param>
        /// <param name="workDir">a working folder other than the one in the settings; null = the settings</param>
        public MainForm(string vaultDir = null, string workDir = null)
        {
            _vaultDir = vaultDir; _workDir = workDir;
            Text = "UCASE RouteFab Connector";
            // with the vault's documents in this window it needs the room for the tree, the files and the picture
            Width = VaultFeature.Installed ? 1180 : 1000; Height = VaultFeature.Installed ? 720 : 620;
            StartPosition = FormStartPosition.CenterScreen;
            WindowPlace.Remember(this, "connector");   // it opens where it was left
            Font = SystemFonts.MessageBoxFont;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 6, 8, 0), FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            top.Controls.AddRange(new Control[] { new Label { Text = "Bill of materials:", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _search, _btnSearch, _btnSettings, _btnVault, _odooLbl, _updateLink });
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 6, 8, 0), FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            bottom.Controls.AddRange(new Control[] { _btnNest, new Label { Width = 20 }, _template });
            _template.Margin = new Padding(3, 9, 3, 3);
            foreach (var c in new[] { new { n = "Code", w = 110 }, new { n = "Product", w = 330 }, new { n = "Components", w = 90 }, new { n = "Sheet (raw material)", w = 230 }, new { n = "Laser work center", w = 140 }, new { n = "DXF / STEP", w = 80 }, new { n = "Drawing", w = 60 } })
                _list.Columns.Add(c.n, c.w);
            // The bills of materials; with the vault installed they are the first tab and the vault's documents the second,
            // in this same window.
            Control boms = this;
            if (VaultFeature.Installed)
            {
                var bomPage = new TabPage("Bills of materials");
                var tabs = new TabControl { Dock = DockStyle.Fill };
                tabs.TabPages.Add(bomPage); tabs.TabPages.Add(_vaultPage);
                // the vault is read when its tab is opened the first time, not when the program starts
                tabs.Selected += (o, e) => { if (e.TabPage == _vaultPage) OpenVaultTab(); };
                Controls.Add(tabs);
                boms = bomPage;
            }
            boms.Controls.Add(_list); boms.Controls.Add(top); boms.Controls.Add(bottom); boms.Controls.Add(_status);
            _list.BringToFront();

            _btnSearch.Click += (o, e) => { var _ = LoadBoms(); };
            _search.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; var _ = LoadBoms(); } };
            _btnSettings.Click += (o, e) => { if (EditSettings()) { var _ = LoadBoms(); } };
            _btnNest.Click += (o, e) => { var _ = Nest(); };
            // The vault's administration (projects, users, access) lives here, the way VaultAdmin was a program of its own -
            // when the vault was installed: it is a part of the setup a person may leave out.
            _btnVault.Visible = VaultFeature.Installed;
            _btnVault.Click += (o, e) => { using (var f = new VaultAdminForm()) f.ShowDialog(this); };
            _updateLink.LinkClicked += (o, e) => { try { System.Diagnostics.Process.Start((string)_updateLink.Tag); } catch { } };
            // "Drawing" column: click PDF -> download the product's (else the BOM's) drawing and open it with the default PDF app.
            _list.MouseClick += (o, e) =>
            {
                var hit = _list.HitTest(e.Location);
                if (hit.Item == null || hit.SubItem == null || hit.Item.SubItems.IndexOf(hit.SubItem) != PdfCol) return;
                var b = (BomInfo)hit.Item.Tag;
                if (b.PdfAttId > 0) { var _ = OpenPdf(b); }
            };
            Shown += async (o, e) =>
            {
                _s = Settings.Load();
                if (string.IsNullOrEmpty(_s.ODOO_API_KEY) || string.IsNullOrEmpty(_s.LC_KEY) || _s.LC_PID == "0")
                {
                    MessageBox.Show("Welcome to UCASE RouteFab. Fill in your RouteFab key (LC_PID, LC_KEY) and the Odoo API key once; they are stored on this PC only.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    if (!EditSettings()) { Close(); return; }
                }
                Apply();
                // Newer version: show what the last check found, then refresh in the background (once a day).
                if (_s.CHECK_UPDATES)
                {
                    ShowUpdate();
                    UpdateCheck.RefreshInBackground(_s.LC_API, () => { try { BeginInvoke((Action)ShowUpdate); } catch { } });
                }
                await LoadBoms();
            };
        }

        /// <summary>The vault's documents, for a person without the CAD program open: look, open, take, attach.</summary>
        void OpenVaultTab()
        {
            if (_vaultView != null) return;
            _vaultView = new VaultFilesPanel(_vaultDir, _workDir) { Dock = DockStyle.Fill };
            _vaultPage.Controls.Add(_vaultView);
        }

        bool EditSettings()
        {
            using (var f = new SettingsForm(_s ?? Settings.Load()))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return false;
                _s = f.Result; _s.Save(); Apply();
                return true;
            }
        }
        void Apply()
        {
            _odoo = new OdooClient(_s.ODOO_URL, _s.ODOO_API_KEY, _s.ODOO_DB);
            _lc = new RouteFabClient(_s.LC_API, _s.LC_PID, _s.LC_KEY);
            _odooLbl.Text = "Odoo: " + _s.ODOO_URL;
        }
        void Status(string s) { _status.Text = s; }

        /// A link next to the Odoo address when a newer version of the add-ins is known; click opens the download.
        void ShowUpdate()
        {
            var info = UpdateCheck.Known();
            _updateLink.Visible = info != null;
            if (info == null) return;
            _updateLink.Text = "New version " + info.Version + " - download";
            _updateLink.Tag = info.Url;
        }

        async Task LoadBoms()
        {
            if (_odoo == null) return;
            string q = _search.Text;
            Status("Loading bills of materials from Odoo...");
            _btnSearch.Enabled = false;
            try
            {
                var boms = await Task.Run(() => OdooExport.Search(_odoo, q));
                _boms = boms;
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (var b in boms)
                {
                    var it = new ListViewItem(new[] { b.Code, b.ProductName, b.Lines.Count.ToString(), b.SheetName, b.LaserOp, b.DxfCount > 0 ? "yes" : "-", b.PdfAttId > 0 ? "PDF" : "-" }) { Tag = b };
                    if (b.PdfAttId > 0) { it.UseItemStyleForSubItems = false; it.SubItems[PdfCol].ForeColor = Color.RoyalBlue; it.SubItems[PdfCol].Font = new Font(Font, FontStyle.Underline); it.ToolTipText = "Drawing: " + b.PdfName + " (click PDF to open)"; }
                    if (b.DxfCount == 0) it.ForeColor = SystemColors.GrayText;
                    _list.Items.Add(it);
                }
                _list.EndUpdate();
                Status(boms.Count + " bills of materials" + (q.Trim() != "" ? " matching \"" + q.Trim() + "\"" : " (newest)") + ". Tick one or more and click Nest in RouteFab. Grey = no DXF or STEP attached. Click PDF to open the drawing.");
            }
            catch (Exception ex)
            {
                Status("Odoo error: " + ex.Message);
                MessageBox.Show("Could not read Odoo:\n" + ex.Message + "\n\nCheck ODOO_URL / ODOO_API_KEY in Settings and that the user has Manufacturing rights.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { _btnSearch.Enabled = true; }
        }

        async Task OpenPdf(BomInfo b)
        {
            if (_pdfBusy) return;
            _pdfBusy = true;
            try
            {
                Status("Downloading " + b.PdfName + " from Odoo...");
                string path = await Task.Run(() => OdooExport.DownloadPdf(_odoo, b));
                if (path == null) { Status("The drawing " + b.PdfName + " has no content in Odoo."); return; }
                Process.Start(path);
                Status("Opened " + b.PdfName + ".");
            }
            catch (Exception ex)
            {
                Status("Could not open the drawing: " + ex.Message);
                MessageBox.Show("Could not open the drawing:\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { _pdfBusy = false; }
        }

        async Task Nest()
        {
            var sel = _list.CheckedItems.Cast<ListViewItem>().Select(i => (BomInfo)i.Tag).ToList();
            if (sel.Count == 0 && _list.SelectedItems.Count == 1) sel.Add((BomInfo)_list.SelectedItems[0].Tag);
            if (sel.Count == 0) { MessageBox.Show("Tick at least one bill of materials.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            _btnNest.Enabled = false;
            try
            {
                // The whole product, exactly as the Odoo module sends it: every ticked BOM is walked down to
                // the last level; the sheet parts found there go to nesting, and RouteFab also gets the tree, the 3D models of
                // the assemblies and the CAD data files (which holes are threads or countersinks).
                Status("Reading the product structure, CAD data files and DXF / STEP / PDF files from Odoo...");
                var fab = await Task.Run(() => FabTree.Walk(_odoo, sel));
                var pkg = await Task.Run(() => OdooExport.Collect(_odoo, OdooExport.ByIds(_odoo, fab.NestBomIds)));
                FabTree.FitSteps(fab, FabTree.StepBudget(fab, pkg));
                if (!pkg.Dxfs.Any(d => !d.Name.ToLowerInvariant().EndsWith(".pdf")) && MessageBox.Show("None of the selected products has a DXF or STEP attachment. RouteFab will open the BOM without parts (you can drop DXF or STEP files there). Continue?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                Status("Creating the RouteFab job...");
                var odoo = new Dictionary<string, object> { { "url", _s.ODOO_URL }, { "apiKey", _s.ODOO_API_KEY } };
                if (!string.IsNullOrEmpty(_s.ODOO_DB)) odoo["db"] = _s.ODOO_DB;
                var body = new Dictionary<string, object>
                {
                    { "bom_csv", pkg.BomCsv }, { "wc_csv", pkg.WcCsv },
                    { "dxfs", pkg.Dxfs.Select(d => new Dictionary<string, object> { { "name", d.Name }, { "b64", d.B64 }, { "source", d.Source } }).ToArray() },
                    { "odoo", odoo }, { "template", _template.Checked },
                    { "templateTmplId", pkg.TemplateTmplId },
                    { "whole", true },
                    { "tree", fab.Nodes.Select(n => n.ToJson()).ToArray() },
                    { "steps", fab.Steps.Select(f => f.ToJson()).ToArray() },
                    { "cads", fab.Cads.Select(f => f.ToJson()).ToArray() },
                };
                var resp = await Task.Run(() => _lc.Post("/odoo-job", body));
                string url = Json.Str(resp, "url");
                if (url == "") throw new Exception("RouteFab did not return a job url.");
                Process.Start(url);
                string left = pkg.SkippedPdfs.Count > 0 ? " Drawings left out to keep the job small: " + string.Join(", ", pkg.SkippedPdfs) + "." : "";
                if (fab.SkippedSteps.Count > 0) left += " 3D models left out to keep the job small: " + string.Join(", ", fab.SkippedSteps) + ".";
                Status("RouteFab opened in the browser with " + string.Join(", ", sel.Select(b => b.Code != "" ? b.Code : b.ProductName)) + ": " + fab.Nodes.Count + " products in the structure, " + fab.NestBomIds.Count + " to nest (" + pkg.Dxfs.Count + " DXF / STEP / PDF), " + fab.Cads.Count + " CAD data files. Nest there and click \"Save to Odoo\". The link works once, for 1 hour." + left);
            }
            catch (Exception ex)
            {
                Status("Error: " + ex.Message);
                MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { _btnNest.Enabled = true; }
        }
    }
}
