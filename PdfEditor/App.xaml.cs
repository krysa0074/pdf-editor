using System.Linq;
using System.Windows;

namespace PdfEditor
{
    public partial class App : Application
    {
        /// <summary>True when the updater has just installed this version and restarted the app.</summary>
        public static bool JustUpdated { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            JustUpdated = e.Args.Contains("--updated");
            if (e.Args.Contains("--uninstall"))
            {
                Uninstaller.Run(quiet: e.Args.Contains("--quiet"));
                Shutdown();
                return;
            }
            var w = new MainWindow();
            MainWindow = w;
            w.Show();
            var files = e.Args.Where(a => !a.StartsWith("--")).ToList();
            if (files.Count > 0)
                _ = w.AddFilesAsync(files, 0);
        }
    }
}
