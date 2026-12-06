using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace PdfEditor
{
    public sealed record UpdateRelease(Version Version, string Tag, string Notes, string InstallerUrl, string PortableUrl, string ChecksumsUrl);

    /// <summary>
    /// Checks GitHub Releases for a newer version, downloads it, verifies its SHA-256 checksum
    /// and installs it (installer for installed copies, in-place swap for portable copies).
    /// </summary>
    public static class Updater
    {
        /// <summary>GitHub repository "owner/name" that publishes the releases.</summary>
        public const string Repo = "krysa0074/pdf-editor";

        public const string InstallerAsset = "PDF-Editor-Instalace.exe";
        public const string PortableAsset = "PdfEditor.exe";
        public const string ChecksumsAsset = "SHA256SUMS.txt";

        private static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PdfEditor-Updater", InstallInfo.Version));
            return c;
        }

        public static Version CurrentVersion => Version.Parse(InstallInfo.Version);

        public static string ReleasesPage => $"https://github.com/{Repo}/releases/latest";

        private static string StateFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PdfEditor", "last-update-check.txt");

        public static bool ShouldAutoCheck()
        {
            try
            {
                if (!File.Exists(StateFile)) return true;
                var last = new DateTime(long.Parse(File.ReadAllText(StateFile).Trim()), DateTimeKind.Utc);
                return DateTime.UtcNow - last > AutoCheckInterval;
            }
            catch { return true; }
        }

        private static void MarkChecked()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StateFile));
                File.WriteAllText(StateFile, DateTime.UtcNow.Ticks.ToString());
            }
            catch { }
        }

        /// <summary>Returns the newest release if it is newer than this app, otherwise null.</summary>
        public static async Task<UpdateRelease> CheckAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var resp = await Http.SendAsync(req);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) { MarkChecked(); return null; }
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            MarkChecked();

            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v) || v <= CurrentVersion) return null;

            string Asset(string name) => root.GetProperty("assets").EnumerateArray()
                .Where(a => string.Equals(a.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.GetProperty("browser_download_url").GetString())
                .FirstOrDefault();

            var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
            return new UpdateRelease(v, tag, notes, Asset(InstallerAsset), Asset(PortableAsset), Asset(ChecksumsAsset));
        }

        public static bool IsInstalledCopy =>
            string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), Path.GetFullPath(InstallInfo.ExePath), StringComparison.OrdinalIgnoreCase);

        /// <summary>Downloads the right file, verifies it and starts the update. The caller then shuts the app down.</summary>
        public static async Task DownloadAndApplyAsync(UpdateRelease r, IProgress<string> progress)
        {
            bool installed = IsInstalledCopy;
            var url = installed ? r.InstallerUrl : r.PortableUrl;
            var name = installed ? InstallerAsset : PortableAsset;
            if (url == null || r.ChecksumsUrl == null)
                throw new InvalidOperationException("Vydání neobsahuje potřebné soubory. Stáhněte novou verzi ručně ze stránky aplikace.");

            var sums = await Http.GetStringAsync(r.ChecksumsUrl);
            var expected = sums.Split('\n')
                .Select(l => l.Trim().Split(new[] { ' ', '*' }, StringSplitOptions.RemoveEmptyEntries))
                .Where(p => p.Length >= 2 && string.Equals(p[^1], name, StringComparison.OrdinalIgnoreCase))
                .Select(p => p[0].ToLowerInvariant())
                .FirstOrDefault()
                ?? throw new InvalidOperationException("Pro stažený soubor chybí kontrolní součet – aktualizace byla zastavena.");

            var dir = Path.Combine(Path.GetTempPath(), "PdfEditorUpdate");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, name);

            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long? total = resp.Content.Headers.ContentLength;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(file);
                var buf = new byte[1 << 16];
                long done = 0;
                int read, lastPct = -1;
                while ((read = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read));
                    done += read;
                    if (total > 0)
                    {
                        int pct = (int)(done * 100 / total.Value);
                        if (pct != lastPct) { lastPct = pct; progress?.Report($"Stahuji aktualizaci… {pct} %"); }
                    }
                }
            }

            progress?.Report("Ověřuji stažený soubor…");
            string actual;
            await using (var fs = File.OpenRead(file))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
            if (actual != expected)
            {
                try { File.Delete(file); } catch { }
                throw new InvalidOperationException("Stažený soubor neodpovídá kontrolnímu součtu (mohl se poškodit). Aktualizace byla zastavena.");
            }

            progress?.Report("Instaluji…");
            if (installed)
            {
                // The installer waits for this app to close, updates it and starts it again.
                Process.Start(new ProcessStartInfo(file, "/update") { UseShellExecute = true });
            }
            else
            {
                // Portable copy: a running exe can be renamed (not deleted), so swap the files and restart.
                var self = Environment.ProcessPath;
                var old = self + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(self, old);
                try { File.Move(file, self); }
                catch { File.Move(old, self); throw; }
                Process.Start(new ProcessStartInfo(self, "--updated") { UseShellExecute = true });
            }
        }

        /// <summary>Removes the previous portable exe left behind by an update.</summary>
        public static void CleanupAfterUpdate()
        {
            try
            {
                var old = Environment.ProcessPath + ".old";
                if (File.Exists(old)) File.Delete(old);
            }
            catch { }
        }
    }
}
