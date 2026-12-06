using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PdfEditor
{
    /// <summary>Where the installer puts things; shared by the installer and the app (for uninstall).</summary>
    public static class InstallInfo
    {
        public const string AppName = "PDF Editor";
        public const string ExeName = "PdfEditor.exe";
        public const string Version = "1.4.5";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PdfEditor";
        public const string ProgId = "PdfEditor.Document";

        /// <summary>Default location for a new installation (per user, no admin rights needed).</summary>
        public static string DefaultInstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

        /// <summary>
        /// Where the app is installed on this computer: the folder the installer recorded in Windows
        /// (the user may have picked any folder), or the default for a new installation.
        /// </summary>
        public static string InstallDir
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    {
                        var dir = k?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(dir)) return dir;
                    }
                }
                catch { }
                return DefaultInstallDir;
            }
        }

        public static string ExePath => Path.Combine(InstallDir, ExeName);

        public static string StartMenuShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");

        public static string DesktopShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

        public static bool IsInstalled => File.Exists(ExePath);

        /// <summary>Removes shortcuts and registry entries created by the installer.</summary>
        public static void RemoveRegistration()
        {
            foreach (var lnk in new[] { StartMenuShortcut, DesktopShortcut })
                try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }

            using (var cu = Registry.CurrentUser)
            {
                cu.DeleteSubKeyTree(UninstallKey, false);
                cu.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
                cu.DeleteSubKeyTree(@"Software\Classes\Applications\" + ExeName, false);
                using (var k = cu.OpenSubKey(@"Software\Classes\.pdf\OpenWithProgids", true))
                    k?.DeleteValue(ProgId, false);
            }
            NotifyAssociationsChanged();
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

        public static void NotifyAssociationsChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }
}
