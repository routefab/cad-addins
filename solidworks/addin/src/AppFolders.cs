// Where the add-ins and the Connector keep their own files on this PC. The folders are named RouteFab. A PC set up by
// a version before 1.17 has them under the earlier name (LaserCAM) until the setup moves them; while that folder is
// the only one, it is used, so nothing is lost when the move could not be done (a file held by another program).
using System;
using System.IO;

namespace RouteFab.SolidWorks
{
    public static class AppFolders
    {
        public const string Name = "RouteFab";
        /// <summary>The name the folders had up to version 1.16.</summary>
        public const string OldName = "LaserCAM";

        /// <summary>%APPDATA%\RouteFab: settings, logs, the export cache.</summary>
        public static string Data
        {
            get { return Pick(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name, OldName); }
        }

        /// <summary>Documents\RouteFab Vault: the working folder of the vault when none is set.</summary>
        public static string DefaultWorkDir
        {
            get { return Pick(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Name + " Vault", OldName + " Vault"); }
        }

        /// <summary>root\name, unless only root\old is there (a PC not moved to the new name yet).</summary>
        public static string Pick(string root, string name, string old)
        {
            string now = Path.Combine(root, name), before = Path.Combine(root, old);
            return !Directory.Exists(now) && Directory.Exists(before) ? before : now;
        }
    }
}
