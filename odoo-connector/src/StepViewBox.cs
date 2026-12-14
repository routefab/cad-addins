// The 3D view of a STEP file inside a window of the Connector: the same local page the browser would show, drawn by
// the web view that is a part of Windows (Microsoft Edge WebView2). The model does not leave this computer: the view
// opens local files only and refuses every other address.
using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using RouteFab.SolidWorks;

namespace RouteFab.Connector
{
    /// <summary>A place in a window where one 3D model is shown and turned with the mouse.</summary>
    public class StepViewBox : UserControl
    {
        readonly Label _note = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, BackColor = Color.White };
        WebView2 _web;
        Task _ready;
        string _shown = "";

        public StepViewBox()
        {
            BackColor = Color.White;
            Controls.Add(_note);
        }

        void Say(string text)
        {
            _note.Text = text;
            _note.Visible = true;
            _note.BringToFront();
        }

        static bool Local(string uri)
        {
            foreach (var start in new[] { "file:", "data:", "blob:", "about:" })
                if (uri.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        async Task Start()
        {
            var env = await CoreWebView2Environment.CreateAsync(null, StepViewer.DataDir, null);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            try { core.Settings.IsReputationCheckingRequired = false; } catch { /* an older web view has no such setting */ }
            // local files only: no other page is opened and nothing is asked from a network address
            core.NavigationStarting += (o, e) => { if (!Local(e.Uri)) e.Cancel = true; };
            core.NewWindowRequested += (o, e) => { e.Handled = true; };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (o, e) => { if (!Local(e.Request.Uri)) e.Response = env.CreateWebResourceResponse(null, 403, "Refused", ""); };
        }

        /// <summary>Shows that model. The model that is already shown is not read again.</summary>
        public async void ShowModel(string stepPath, string name)
        {
            string key = stepPath + "|" + File.GetLastWriteTimeUtc(stepPath).Ticks;
            if (key == _shown) return;
            _shown = key;
            Say("Reading the 3D model...");
            try
            {
                string page = StepViewer.WritePage(stepPath, name);
                if (_web == null)
                {
                    _web = new WebView2 { Dock = DockStyle.Fill };
                    Controls.Add(_web);
                    _note.BringToFront();
                    _ready = Start();
                }
                await _ready;
                if (key != _shown || IsDisposed) return;   // another model was asked for meanwhile
                _web.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
                _note.Visible = false;
            }
            catch (Exception ex)
            {
                if (key != _shown || IsDisposed) return;
                _shown = "";
                Say("The 3D view could not be shown here:\n" + ex.Message);
            }
        }
    }

    /// <summary>A 3D model in a window of its own: the same view, large.</summary>
    public class StepViewForm : Form
    {
        public StepViewForm(string path, string name)
        {
            Text = name + "  -  " + Path.GetFileName(path);
            Width = 1000; Height = 720;
            MinimumSize = new Size(360, 260);
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-step");
            Font = SystemFonts.MessageBoxFont;
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;
            var box = new StepViewBox { Dock = DockStyle.Fill };
            Controls.Add(box);
            Shown += (o, e) => box.ShowModel(path, name);
        }
    }
}
