// Tests of the add-in settings (src\Settings.cs) that need no SolidWorks: what the Odoo number is taken from.
// The source of the Odoo number is a choice from a list - one setting with three
// values (file name, title, custom property) instead of a tick box; a settings file written by an older version,
// which had the tick box ODOO_NUMBER_IS_FILE_NAME, must keep its meaning.
using System;
using System.Collections.Generic;
using RouteFab.SolidWorks;

static class SettingsTest
{
    static int _failed, _run;

    static bool CanReadOld(string stored)
    {
        try
        {
            System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(stored.Substring("dpapi:".Length)),
                System.Text.Encoding.UTF8.GetBytes("LaserCAM-settings-v1"), System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return true;
        }
        catch { return false; }
    }

    static void Check(string name, bool ok, string detail = "")
    {
        _run++;
        if (!ok) _failed++;
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (detail != "" ? "  ->  " + detail : ""));
    }

    static Settings From(Dictionary<string, object> d)
    {
        var s = new Settings();
        s.Apply(d);
        return s;
    }

    static int Main()
    {
        Check("a new settings object takes the number from the custom property, as before", new Settings().NumberFrom == Settings.FromProperty);
        Check("the choice is read from the file", From(new Dictionary<string, object> { { "ODOO_NUMBER_FROM", "title" } }).NumberFrom == Settings.FromTitle);
        Check("old file with the tick box on: the file name", From(new Dictionary<string, object> { { "ODOO_NUMBER_IS_FILE_NAME", true } }).NumberFrom == Settings.FromFileName);
        Check("old file with the tick box off: the custom property", From(new Dictionary<string, object> { { "ODOO_NUMBER_IS_FILE_NAME", false } }).NumberFrom == Settings.FromProperty);
        Check("the new choice wins over the old tick box", From(new Dictionary<string, object> { { "ODOO_NUMBER_IS_FILE_NAME", true }, { "ODOO_NUMBER_FROM", "property" } }).NumberFrom == Settings.FromProperty);
        Check("a value nobody knows is read as the custom property", From(new Dictionary<string, object> { { "ODOO_NUMBER_FROM", "somewhere" } }).NumberFrom == Settings.FromProperty);
        var saved = new Settings { ODOO_NUMBER_FROM = Settings.FromFileName }.ToDictionary();
        Check("the file keeps the choice and no longer the old tick box", (string)saved["ODOO_NUMBER_FROM"] == "filename" && !saved.ContainsKey("ODOO_NUMBER_IS_FILE_NAME"));
        Check("the list offers the three sources, the custom property last", Settings.NumberSources.Length == 3 && Settings.NumberSources[0][0] == Settings.FromFileName && Settings.NumberSources[1][0] == Settings.FromTitle && Settings.NumberSources[2][0] == Settings.FromProperty);

        // The "Read data..." button is hidden unless switched on in the settings.
        Check("the Read data button is hidden unless the setting is switched on", !new Settings().SHOW_READ_DATA && From(new Dictionary<string, object> { { "SHOW_READ_DATA", true } }).SHOW_READ_DATA);

        // The new name (1.17): keys saved by an earlier version, protected under the earlier name, are still read;
        // new ones are protected under the new name.
        byte[] old = System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes("secret-1"),
            System.Text.Encoding.UTF8.GetBytes("LaserCAM-settings-v1"), System.Security.Cryptography.DataProtectionScope.CurrentUser);
        Check("a key saved by an earlier version is still read", Settings.Unprotect("dpapi:" + Convert.ToBase64String(old)) == "secret-1");
        Check("a key saved now is read back", Settings.Unprotect(Settings.Protect("secret-2")) == "secret-2");
        Check("a key saved now is not readable under the earlier name only", !CanReadOld(Settings.Protect("secret-3")));

        // The own folders (AppFolders.cs): RouteFab, unless only the earlier LaserCAM one is there.
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lc-appfolders-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        try
        {
            Check("a new PC: the RouteFab folder", AppFolders.Pick(root, "RouteFab", "LaserCAM") == System.IO.Path.Combine(root, "RouteFab"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "LaserCAM"));
            Check("only the earlier folder is there (not moved): it is used", AppFolders.Pick(root, "RouteFab", "LaserCAM") == System.IO.Path.Combine(root, "LaserCAM"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "RouteFab"));
            Check("both are there: the RouteFab one", AppFolders.Pick(root, "RouteFab", "LaserCAM") == System.IO.Path.Combine(root, "RouteFab"));
        }
        finally { try { System.IO.Directory.Delete(root, true); } catch { } }

        Console.WriteLine();
        Console.WriteLine(_failed == 0 ? "ALL " + _run + " PASSED" : _failed + " OF " + _run + " FAILED");
        return _failed;
    }
}
