// The vault is a part of the setup a person may leave out.
// The setup writes the choice into the registry; the SolidWorks add-in and the Connector read it
// here and show nothing of the vault when it was left out: no button, no task pane window, no settings, no
// administration. The code of the vault stays in the same files - it is only never reached.
using System;
using Microsoft.Win32;

namespace LaserCAM.SolidWorks
{
    public static class VaultFeature
    {
        public const string KeyPath = @"SOFTWARE\UCASE\RouteFab";
        public const string ValueName = "Vault";

        static bool? _installed;

        /// <summary>True unless the setup was told to leave the vault out. An installation made by hand (no setup,
        /// nothing in the registry) has everything.</summary>
        public static bool Installed
        {
            get
            {
                if (_installed == null) _installed = FromValue(ReadValue());
                return _installed.Value;
            }
        }

        /// <summary>What the registry value means: 0 = left out; anything else, or no value at all = installed.</summary>
        public static bool FromValue(object value)
        {
            if (value == null) return true;
            try { return Convert.ToInt64(value) != 0; }
            catch { return true; }
        }

        static object ReadValue()
        {
            // The setup is a 64-bit one; a 32-bit registry view would not see what it wrote.
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = root.OpenSubKey(KeyPath))
                    {
                        object v = key == null ? null : key.GetValue(ValueName);
                        if (v != null) return v;
                    }
                }
                catch { /* not readable: as if nothing was written */ }
            }
            return null;
        }
    }
}
