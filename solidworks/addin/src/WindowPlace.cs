// Where the person left a window is where it opens next time.
// Every window of the add-in and of the Connector has a
// name here; its place is kept in %APPDATA%\LaserCAM\windows.txt, one line "name=x,y". A place that is on no screen
// now (the screen is off or gone) is not used: the window then opens where it would have opened anyway.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace LaserCAM.SolidWorks
{
    public static class WindowPlace
    {
        static readonly object Gate = new object();
        static Dictionary<string, Point> _places;
        /// <summary>For the checks: another file than the person's own.</summary>
        internal static string FileOverride;

        static string FilePath
        {
            get { return FileOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserCAM", "windows.txt"); }
        }

        static Dictionary<string, Point> Places()
        {
            if (_places != null) return _places;
            var d = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        string[] xy = eq < 1 ? new string[0] : line.Substring(eq + 1).Split(',');
                        int x, y;
                        if (xy.Length == 2 && int.TryParse(xy[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) && int.TryParse(xy[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y))
                            d[line.Substring(0, eq).Trim()] = new Point(x, y);
                    }
            }
            catch { /* unreadable: as if nothing was remembered */ }
            return _places = d;
        }

        /// <summary>Forgets what was read from the file (for the checks).</summary>
        internal static void Reload() { lock (Gate) _places = null; }

        public static Point? Get(string name)
        {
            lock (Gate)
            {
                Point p;
                return Places().TryGetValue(name, out p) ? (Point?)p : null;
            }
        }

        public static void Set(string name, Point at) { lock (Gate) Places()[name] = at; }

        public static void Save()
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var lines = new List<string>();
                    foreach (var kv in Places()) lines.Add(kv.Key + "=" + kv.Value.X.ToString(CultureInfo.InvariantCulture) + "," + kv.Value.Y.ToString(CultureInfo.InvariantCulture));
                    lines.Sort(StringComparer.OrdinalIgnoreCase);
                    File.WriteAllLines(FilePath, lines.ToArray());
                }
                catch { /* the place is a convenience: never a reason to fail */ }
            }
        }

        /// <summary>Can a window stand there now? Its title bar has to be on a screen that is on: enough of it to
        /// take hold of and drag.</summary>
        public static bool Usable(Rectangle window)
        {
            var grip = new Rectangle(window.Left, window.Top, Math.Max(1, window.Width), 30);
            foreach (var screen in Screen.AllScreens)
            {
                var seen = Rectangle.Intersect(screen.WorkingArea, grip);
                if (seen.Width >= Math.Min(120, grip.Width) && seen.Height >= 20) return true;
            }
            return false;
        }

        /// <summary>The place a window of that name should open at, or null: nothing remembered, or not on a screen now.</summary>
        public static Point? PlaceFor(string name, Size size)
        {
            Point? at = Get(name);
            return at.HasValue && Usable(new Rectangle(at.Value, size)) ? at : null;
        }

        /// <summary>Call in the constructor of a window: it opens where a window of that name was left, and the place
        /// it is moved to is remembered. A window that is never moved keeps opening where the program puts it.</summary>
        public static void Remember(Form form, string name)
        {
            Point shownAt = Point.Empty;
            bool shown = false;
            form.Load += delegate
            {
                // after the form has centred itself (Form.OnLoad does that before this event)
                Point? at = PlaceFor(name, form.Size);
                if (at.HasValue) form.Location = at.Value;
            };
            form.Shown += delegate { shownAt = form.Location; shown = true; };
            form.FormClosed += delegate
            {
                if (!shown || form.WindowState != FormWindowState.Normal || form.Location == shownAt) return;
                Set(name, form.Location);
                Save();
            };
        }
    }
}
