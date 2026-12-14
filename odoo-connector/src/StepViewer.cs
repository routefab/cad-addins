// The 3D view of a STEP file on this computer. The Connector writes a small page that carries the model itself and
// points to the viewer's scripts beside the program. The page is drawn inside the Connector's own window by the web
// view that is a part of Windows (StepViewBox.cs); where Windows has none, it opens in the person's browser from a
// file. Nothing is sent anywhere: the STEP reader runs inside the page from local files.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace RouteFab.Connector
{
    public static class StepViewer
    {
        /// <summary>A folder of the viewer's files other than the one beside the program (the window check sets it).</summary>
        public static string Dir;
        static readonly string[] Parts = { "viewer.css", "occt-wasm.js", "occt.js", "viewer.js" };
        /// <summary>Models above this size are not put into a page: a browser tab would not hold them.</summary>
        public const long MaxBytes = 80L * 1024 * 1024;

        static string Folder { get { return Dir ?? Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? "", "viewer"); } }

        /// <summary>The viewer's files are here (it is a part of the setup a person may leave out).</summary>
        public static bool Installed
        {
            get
            {
                foreach (var f in Parts) if (!File.Exists(Path.Combine(Folder, f))) return false;
                return true;
            }
        }

        static string Url(string file) { return new Uri(Path.Combine(Folder, file)).AbsoluteUri; }

        /// <summary>The page for that model, as text.</summary>
        public static string Page(string stepPath, string name)
        {
            var info = new FileInfo(stepPath);
            if (info.Length > MaxBytes) throw new InvalidOperationException("The model is too large for the 3D view (" + (info.Length / 1048576) + " MB).");
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var page = new StringBuilder();
            page.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            page.Append("<title>").Append(WebUtility.HtmlEncode(name)).Append(" - 3D view</title>\n");
            page.Append("<link rel=\"stylesheet\" href=\"").Append(Url("viewer.css")).Append("\">\n</head>\n<body>\n");
            page.Append("<script>window.ROUTEFAB_MODEL={name:").Append(json.Serialize(name ?? "")).Append(",step:\"").Append(Convert.ToBase64String(File.ReadAllBytes(stepPath))).Append("\"};</script>\n");
            foreach (var f in new[] { "occt-wasm.js", "occt.js", "viewer.js" }) page.Append("<script src=\"").Append(Url(f)).Append("\"></script>\n");
            page.Append("</body>\n</html>\n");
            return page.ToString();
        }

        /// <summary>Writes the page into the temporary folder. Returns the page's path.</summary>
        public static string WritePage(string stepPath, string name)
        {
            string dir = Path.Combine(Path.GetTempPath(), "RouteFab-view");
            Directory.CreateDirectory(dir);
            var safe = new StringBuilder();
            foreach (char c in Path.GetFileNameWithoutExtension(stepPath)) safe.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            string page = Path.Combine(dir, (safe.Length == 0 ? "model" : safe.ToString()) + ".html");
            File.WriteAllText(page, Page(stepPath, name), new UTF8Encoding(false));
            return page;
        }

        /// <summary>Writes the page and opens it in the browser. Returns the page's path.</summary>
        public static string Open(string stepPath, string name)
        {
            string page = WritePage(stepPath, name);
            Process.Start(page);
            return page;
        }

        // ---------------- the view inside the Connector's window ----------------
        /// <summary>Where the web view keeps its own files (the folder of the program cannot be written to).
        /// The window check sets another one.</summary>
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RouteFab.SolidWorks.AppFolders.Name, "WebView2");

        static bool? _embedded;
        /// <summary>The model can be drawn inside the Connector's window: Windows has the web view and the control's
        /// files are beside the program. Otherwise the page opens in the browser.</summary>
        public static bool Embedded
        {
            get
            {
                if (_embedded == null)
                {
                    try { _embedded = Probe(); }
                    catch { _embedded = false; }   // no web view in this Windows, or the control's files are not there
                }
                return _embedded.Value;
            }
        }

        // apart, so that a missing file of the control is an exception here and not where the property is read
        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool Probe()
        {
            string loader = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? "", "webview2", Environment.Is64BitProcess ? "x64" : "x86");
            if (!File.Exists(Path.Combine(loader, "WebView2Loader.dll"))) return false;
            Microsoft.Web.WebView2.Core.CoreWebView2Environment.SetLoaderDllFolderPath(loader);
            return !string.IsNullOrEmpty(Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(null));
        }
    }
}
