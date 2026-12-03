// Looks at the vault's windows without showing them: each is built against a real vault folder and painted into a
// PNG file (nothing appears on the screen), so the layout can be checked by eye and a crash while building shows up
// here, not in SolidWorks. Also saves the preview picture Windows gives for one CAD file.
//
//   vault-ui-check.exe <vault folder> <output folder> [a CAD file for the preview]
//
// The settings file is not written; the administration window is given the vault folder directly.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LaserCAM.SolidWorks;
using LaserCAM.OdooConnector;

static class VaultUiCheck
{
    static void Paint(Control c, string file)
    {
        // A window paints its inside only while it is shown: it is shown far outside the screen, without a taskbar
        // button, painted and hidden again - nothing appears to the person at the computer.
        var f = c as Form;
        if (f != null && !f.Visible) { f.ShowInTaskbar = false; f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-32000, -32000); f.Show(); }
        Application.DoEvents();
        using (var b = new Bitmap(c.Width, c.Height))
        {
            c.DrawToBitmap(b, new Rectangle(0, 0, c.Width, c.Height));
            b.Save(file, ImageFormat.Png);
        }
        Console.WriteLine("painted " + Path.GetFileName(file) + " " + c.Width + "x" + c.Height);
    }
    static IEnumerable<Control> All(Control c) { foreach (Control x in c.Controls) { yield return x; foreach (var d in All(x)) yield return d; } }

    [STAThread]
    static int Main(string[] args)
    {
        string vaultDir = args[0], outDir = args[1];
        Directory.CreateDirectory(outDir);
        Application.EnableVisualStyles();
        var vault = Vault.Open(vaultDir);
        var list = Vault.List(vault, Path.Combine(outDir, "work"), Environment.UserName);
        Console.WriteLine("list: " + list.Items.Count + " documents, " + list.Projects.Count + " projects, admin " + list.Admin);

        // the pictures of the tree, in a row, enlarged
        using (var strip = new Bitmap(VaultUi.Icons.Images.Count * 40, 40))
        {
            using (var g = Graphics.FromImage(strip))
            {
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                for (int i = 0; i < VaultUi.Icons.Images.Count; i++) g.DrawImage(VaultUi.Icons.Images[i], i * 40 + 4, 4, 32, 32);
            }
            strip.Save(Path.Combine(outDir, "icons.png"), ImageFormat.Png);
        }

        if (args.Length > 2)
        {
            var t = VaultUi.Thumbnail(args[2], 256);
            Console.WriteLine("preview of " + Path.GetFileName(args[2]) + ": " + (t == null ? "NONE" : t.Width + "x" + t.Height));
            if (t != null) t.Save(Path.Combine(outDir, "preview.png"), ImageFormat.Png);
        }

        // the check-in list
        var docs = new List<VaultCheckInDoc>();
        foreach (var r in list.Items.Take(9))
        {
            int n = docs.Count;
            docs.Add(new VaultCheckInDoc
            {
                Name = r.Name, CadPath = r.CadFile, IsAssembly = r.Kind == "assembly", Revision = n < 2 ? "" : r.Label,
                State = n < 2 ? "new" : n < 5 ? "changed" : n < 6 ? "theirs" : n < 7 ? "release" : "same",
                Says = n < 2 ? "new - goes into the vault as A-01" : n < 5 ? "next revision " + Vault.NextLabel(Vault.ReadItem(vault, r.Name), false) : n < 6 ? "owned by jonas - left as it is" : n < 7 ? "no changes - only the ownership is given back" : "no changes",
            });
        }
        using (var dlg = new VaultCheckInDialog("1000-FRAME-ASM.SLDASM", docs, list.Projects, list.Projects.FirstOrDefault() ?? ""))
            Paint(dlg, Path.Combine(outDir, "checkin.png"));

        // the administration window, each tab
        using (var admin = new VaultAdminForm(vaultDir))
        {
            var tabs = admin.Controls.OfType<TabControl>().First();
            for (int i = 0; i < tabs.TabPages.Count; i++)
            {
                tabs.SelectedIndex = i;
                Paint(admin, Path.Combine(outDir, "admin-" + (i + 1) + ".png"));
            }
        }
        return 0;
    }
}
