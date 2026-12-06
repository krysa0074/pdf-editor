using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace PdfEditor
{
    /// <summary>Runs when Windows "Uninstall" is used (PdfEditor.exe --uninstall).</summary>
    public static class Uninstaller
    {
        public static void Run(bool quiet)
        {
            if (!quiet && MessageBox.Show("Opravdu odinstalovat PDF Editor z tohoto počítače?", "Odinstalovat PDF Editor",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            InstallInfo.RemoveRegistration();

            if (!quiet && Directory.Exists(SignatureStore.Folder) &&
                MessageBox.Show("Smazat také uložené podpisy?", "Odinstalovat PDF Editor",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try { Directory.Delete(Path.GetDirectoryName(SignatureStore.Folder), true); } catch { }
            }

            // Delete the program files only if we are running from the installed location,
            // never a portable copy somewhere else (e.g. on the Desktop).
            var self = Environment.ProcessPath ?? "";
            if (string.Equals(Path.GetFullPath(self), Path.GetFullPath(InstallInfo.ExePath), StringComparison.OrdinalIgnoreCase))
            {
                var dir = InstallInfo.InstallDir;
                var cmd = $"/c ping 127.0.0.1 -n 3 > nul & del /f /q \"{InstallInfo.ExePath}\" & rmdir /q \"{dir}\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            }

            if (!quiet)
                MessageBox.Show("PDF Editor byl odinstalován.", "Odinstalovat PDF Editor", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
