using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PdfEditor;

namespace PdfEditorSetup
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // /silent [/dir=C:\Folder] installs without UI (for automated testing or admins)
            if (args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase)))
            {
                var dirArg = args.FirstOrDefault(a => a.StartsWith("/dir=", StringComparison.OrdinalIgnoreCase));
                var dir = dirArg != null ? dirArg.Substring(5).Trim('"') : InstallInfo.InstallDir;
                try { Installer.Install(dir, desktop: true, openWith: true); return 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            }
            // /update is started by the app's updater: wait for the app to close, keep the user's
            // earlier choices, then start the new version.
            if (args.Any(a => a.Equals("/update", StringComparison.OrdinalIgnoreCase)))
            {
                for (int i = 0; i < 40 && Installer.AppIsRunning(); i++) Thread.Sleep(250);
                bool desktop = !InstallInfo.IsInstalled || File.Exists(InstallInfo.DesktopShortcut);
                bool openWith;
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + InstallInfo.ProgId)) openWith = k != null || !InstallInfo.IsInstalled;
                try
                {
                    Installer.Install(InstallInfo.InstallDir, desktop, openWith);
                    // --updated lets the new version know it was just updated (e.g. to show what's new once)
                    Process.Start(new ProcessStartInfo(InstallInfo.ExePath, "--updated") { UseShellExecute = true, WorkingDirectory = InstallInfo.InstallDir });
                    return 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Aktualizace PDF Editoru se nezdařila:\n" + ex.Message, "PDF Editor", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
            var app = new Application();
            return app.Run(new SetupWindow());
        }
    }

    public static class Installer
    {
        public static void Install(string dir, bool desktop, bool openWith)
        {
            dir = Path.GetFullPath(dir);
            var previousExe = InstallInfo.IsInstalled ? InstallInfo.ExePath : null;
            var exe = Path.Combine(dir, InstallInfo.ExeName);
            try
            {
                Directory.CreateDirectory(dir);
                var tmp = exe + ".new";
                using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(InstallInfo.ExeName))
                using (var fs = File.Create(tmp))
                    res.CopyTo(fs);
                if (File.Exists(exe)) File.Delete(exe);
                File.Move(tmp, exe);
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Do složky „{dir}“ nelze zapisovat (vyžaduje oprávnění správce). Zvolte prosím jinou složku, např. ve svých Dokumentech.");
            }

            // Record the location first: shortcuts, "Open with", updates and uninstall all read it from here.
            RegisterUninstall(dir);

            // Moved to a different folder? Remove the old copy.
            if (previousExe != null && !string.Equals(Path.GetFullPath(previousExe), exe, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(previousExe);
                    var oldDir = Path.GetDirectoryName(previousExe);
                    if (Directory.Exists(oldDir) && !Directory.EnumerateFileSystemEntries(oldDir).Any()) Directory.Delete(oldDir);
                }
                catch { }
            }

            CreateShortcut(InstallInfo.StartMenuShortcut);
            if (desktop) CreateShortcut(InstallInfo.DesktopShortcut);
            else if (File.Exists(InstallInfo.DesktopShortcut)) File.Delete(InstallInfo.DesktopShortcut);

            RegisterOpenWith(openWith);
            InstallInfo.NotifyAssociationsChanged();
        }

        private static void CreateShortcut(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic lnk = shell.CreateShortcut(path);
            lnk.TargetPath = InstallInfo.ExePath;
            lnk.WorkingDirectory = InstallInfo.InstallDir;
            lnk.IconLocation = InstallInfo.ExePath + ",0";
            lnk.Description = "Úpravy PDF: slučování, pořadí stránek, komprese, podpisy, OCR";
            lnk.Save();
        }

        private static void RegisterOpenWith(bool enable)
        {
            var cu = Registry.CurrentUser;
            if (!enable)
            {
                cu.DeleteSubKeyTree(@"Software\Classes\" + InstallInfo.ProgId, false);
                cu.DeleteSubKeyTree(@"Software\Classes\Applications\" + InstallInfo.ExeName, false);
                using (var k = cu.OpenSubKey(@"Software\Classes\.pdf\OpenWithProgids", true)) k?.DeleteValue(InstallInfo.ProgId, false);
                return;
            }
            var exe = InstallInfo.ExePath;
            var command = $"\"{exe}\" \"%1\"";
            using (var k = cu.CreateSubKey(@"Software\Classes\" + InstallInfo.ProgId))
            {
                k.SetValue("", "PDF dokument");
                k.SetValue("FriendlyTypeName", "PDF dokument");
                using (var i = k.CreateSubKey("DefaultIcon")) i.SetValue("", exe + ",0");
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", command);
            }
            using (var k = cu.CreateSubKey(@"Software\Classes\Applications\" + InstallInfo.ExeName))
            {
                k.SetValue("FriendlyAppName", InstallInfo.AppName);
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", command);
                using (var t = k.CreateSubKey("SupportedTypes")) t.SetValue(".pdf", "");
            }
            // Adds PDF Editor to "Open with" without changing the user's default PDF viewer.
            using (var k = cu.CreateSubKey(@"Software\Classes\.pdf\OpenWithProgids"))
                k.SetValue(InstallInfo.ProgId, new byte[0], RegistryValueKind.None);
        }

        private static void RegisterUninstall(string dir)
        {
            var exe = Path.Combine(dir, InstallInfo.ExeName);
            using (var k = Registry.CurrentUser.CreateSubKey(InstallInfo.UninstallKey))
            {
                k.SetValue("DisplayName", InstallInfo.AppName);
                k.SetValue("DisplayVersion", InstallInfo.Version);
                k.SetValue("Publisher", InstallInfo.AppName);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
                k.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
            }
        }

        public static bool AppIsRunning() =>
            Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallInfo.ExeName)).Any();
    }

    public sealed class SetupWindow : Window
    {
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));

        private readonly StackPanel _body = new StackPanel();
        private string _chosenDir;
        private readonly StackPanel _buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        public SetupWindow()
        {
            Title = "Instalace – " + InstallInfo.AppName;
            Width = 520; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            Background = Brushes.White;
            try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
            var logo = new Image { Width = 56, Height = 56, Margin = new Thickness(0, 0, 16, 0) };
            try
            {
                var dec = new IconBitmapDecoder(new Uri("pack://application:,,,/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                logo.Source = dec.Frames.OrderByDescending(f => f.PixelWidth).First();
            }
            catch { }
            DockPanel.SetDock(logo, Dock.Left);
            header.Children.Add(logo);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = InstallInfo.AppName, FontSize = 22, FontWeight = FontWeights.SemiBold });
            titles.Children.Add(new TextBlock { Text = "Verze " + InstallInfo.Version + " · úpravy PDF bez internetu", Foreground = Muted });
            header.Children.Add(titles);

            var root = new StackPanel { Margin = new Thickness(26, 22, 26, 20) };
            root.Children.Add(header);
            root.Children.Add(_body);
            _buttons.Margin = new Thickness(0, 22, 0, 0);
            root.Children.Add(_buttons);
            Content = root;

            ShowWelcome();
        }

        private Button MakeButton(string text, bool primary)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(18, 7, 18, 7),
                Margin = new Thickness(8, 0, 0, 0),
                MinWidth = 100
            };
            if (primary) { b.Background = Accent; b.Foreground = Brushes.White; b.BorderBrush = Accent; b.IsDefault = true; }
            return b;
        }

        private void ShowWelcome()
        {
            bool update = InstallInfo.IsInstalled;
            _body.Children.Clear();
            _buttons.Children.Clear();

            _body.Children.Add(new TextBlock
            {
                Text = update
                    ? "PDF Editor už je v tomto počítači nainstalovaný. Instalace ho aktualizuje na tuto verzi."
                    : "Tento průvodce nainstaluje PDF Editor do vašeho počítače.",
                TextWrapping = TextWrapping.Wrap
            });
            _body.Children.Add(new TextBlock { Text = "Umístění:", Foreground = Muted, Margin = new Thickness(0, 14, 0, 2) });
            var dirBox = new TextBox { Text = _chosenDir ?? InstallInfo.InstallDir, Padding = new Thickness(4, 3, 4, 3), VerticalContentAlignment = VerticalAlignment.Center };
            var change = MakeButton("Změnit…", false);
            change.Padding = new Thickness(12, 4, 12, 4);
            change.Click += (_, _) =>
            {
                using (var dlg = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Vyberte složku, do které se PDF Editor nainstaluje",
                    SelectedPath = Directory.Exists(dirBox.Text) ? dirBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    ShowNewFolderButton = true
                })
                {
                    if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    var picked = dlg.SelectedPath;
                    // Picking e.g. "D:\Programy" installs into "D:\Programy\PDF Editor".
                    if (!string.Equals(Path.GetFileName(picked.TrimEnd('\\')), InstallInfo.AppName, StringComparison.OrdinalIgnoreCase))
                        picked = Path.Combine(picked, InstallInfo.AppName);
                    dirBox.Text = picked;
                }
            };
            var dirRow = new DockPanel();
            DockPanel.SetDock(change, Dock.Right);
            dirRow.Children.Add(change);
            dirRow.Children.Add(dirBox);
            _body.Children.Add(dirRow);

            bool hadDesktop = !update || File.Exists(InstallInfo.DesktopShortcut);
            bool hadOpenWith;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + InstallInfo.ProgId)) hadOpenWith = !update || k != null;
            var cbDesktop = new CheckBox { Content = "Vytvořit zástupce na ploše", IsChecked = hadDesktop, Margin = new Thickness(0, 16, 0, 6) };
            var cbOpenWith = new CheckBox { Content = "Přidat do nabídky „Otevřít v programu“ u PDF souborů", IsChecked = hadOpenWith };
            _body.Children.Add(cbDesktop);
            _body.Children.Add(cbOpenWith);
            _body.Children.Add(new TextBlock
            {
                Text = "Výchozí prohlížeč PDF se nezmění. Do výchozí složky se instaluje bez oprávnění správce. Program lze kdykoli odinstalovat v Nastavení → Aplikace a aktualizace si najde sám.",
                Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0)
            });

            var install = MakeButton(update ? "Aktualizovat" : "Nainstalovat", true);
            var cancel = MakeButton("Zrušit", false);
            cancel.IsCancel = true;
            cancel.Click += (_, _) => Close();
            install.Click += async (_, _) =>
            {
                while (Installer.AppIsRunning())
                {
                    if (MessageBox.Show(this, "PDF Editor je právě spuštěný. Zavřete ho prosím a klikněte na OK.", Title,
                            MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
                }
                bool desktop = cbDesktop.IsChecked == true, openWith = cbOpenWith.IsChecked == true;
                var dir = dirBox.Text.Trim().Trim('"');
                if (dir.Length == 0 || !Path.IsPathRooted(dir))
                {
                    MessageBox.Show(this, "Zadejte celou cestu ke složce, např. C:\\Programy\\PDF Editor.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _chosenDir = dir;
                ShowProgress();
                try
                {
                    await Task.Run(() => Installer.Install(dir, desktop, openWith));
                    ShowDone(update);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Instalace se nezdařila:\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
                    ShowWelcome();
                }
            };
            _buttons.Children.Add(install);
            _buttons.Children.Add(cancel);
        }

        private void ShowProgress()
        {
            _body.Children.Clear();
            _buttons.Children.Clear();
            _body.Children.Add(new TextBlock { Text = "Instaluji…" });
            _body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 12, 0, 0) });
        }

        private void ShowDone(bool update)
        {
            _body.Children.Clear();
            _buttons.Children.Clear();
            _body.Children.Add(new TextBlock
            {
                Text = update ? "✔  PDF Editor byl aktualizován." : "✔  PDF Editor byl nainstalován.",
                FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D))
            });
            _body.Children.Add(new TextBlock
            {
                Text = "Najdete ho v nabídce Start. PDF soubory můžete otevírat i pravým tlačítkem → Otevřít v programu → PDF Editor.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
            });
            var cbRun = new CheckBox { Content = "Spustit PDF Editor", IsChecked = true, Margin = new Thickness(0, 16, 0, 0) };
            _body.Children.Add(cbRun);
            var finish = MakeButton("Dokončit", true);
            finish.Click += (_, _) =>
            {
                if (cbRun.IsChecked == true)
                    try { Process.Start(new ProcessStartInfo(InstallInfo.ExePath) { UseShellExecute = true, WorkingDirectory = InstallInfo.InstallDir }); } catch { }
                Close();
            };
            _buttons.Children.Add(finish);
        }
    }
}
