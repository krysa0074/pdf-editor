using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PdfEditor
{
    public partial class MainWindow : Window
    {
        private const string DragFormat = "PdfEditor.Pages";
        private const string PdfFilter = "PDF dokumenty (*.pdf)|*.pdf";
        private const string ImageFilter = "Obrázky (*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif)|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif";

        public ObservableCollection<PageItem> Pages { get; } = new();
        private readonly Stack<List<(PageItem item, int rotation, List<Overlay> overlays)>> _undo = new();
        private string _currentPath;

        public MainWindow()
        {
            InitializeComponent();
            VersionHint.Text = "Verze " + InstallInfo.Version;
            PageList.ItemsSource = Pages;
            Pages.CollectionChanged += (_, _) => Refresh();
            Refresh();
            Loaded += async (_, _) =>
            {
                Updater.CleanupAfterUpdate();
                if (App.JustUpdated) LoveNote.ShowIfDue(this);
                // Look for a new version at every start and then regularly while the app stays open.
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(3) };
                timer.Tick += async (_, _) => await CheckForUpdatesAsync(manual: false);
                timer.Start();
                await Task.Delay(1500);   // let the window finish appearing first
                await CheckForUpdatesAsync(manual: false);
                await Task.Delay(15000);
                Updater.CleanupAfterUpdate();
            };
        }

        // ---------- updates ----------

        private UpdateRelease _pendingUpdate;
        private Version _offeredVersion;   // a version the user already said "later" to in this session

        private async Task CheckForUpdatesAsync(bool manual)
        {
            try
            {
                if (manual) Status("Hledám aktualizace…");
                var r = await Updater.CheckAsync();
                if (r != null)
                {
                    _pendingUpdate = r;
                    UpdateText.Text = $"Je dostupná nová verze {r.Version.ToString(3)} (máte {InstallInfo.Version}).";
                    UpdateBar.Visibility = Visibility.Visible;
                    if (manual) Status("Nalezena nová verze.");
                    if (manual || r.Version != _offeredVersion) OfferUpdate(r);
                }
                else if (manual)
                {
                    Status("Máte nejnovější verzi.");
                    MessageBox.Show(this, $"Máte nejnovější verzi ({InstallInfo.Version}).", "Aktualizace", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                if (manual)
                    MessageBox.Show(this, "Aktualizace se nepodařilo zkontrolovat. Jste připojeni k internetu?\n\n" + ex.Message,
                        "Aktualizace", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(manual: true);

        private void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;

        private void UpdateNotes_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingUpdate == null) return;
            var notes = string.IsNullOrWhiteSpace(_pendingUpdate.Notes) ? "(bez popisu)" : _pendingUpdate.Notes.Trim();
            MessageBox.Show(this, notes, $"Novinky ve verzi {_pendingUpdate.Version.ToString(3)}", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>Asks right away whether to install the new version (the bar stays visible if the user says later).</summary>
        private void OfferUpdate(UpdateRelease r)
        {
            _offeredVersion = r.Version;
            if (IsBusy) return;   // don't interrupt a running save/compress; the bar is still there
            var notes = string.IsNullOrWhiteSpace(r.Notes) ? "" : "\n\nCo je nového:\n" + r.Notes.Trim();
            var answer = MessageBox.Show(this,
                $"Je dostupná nová verze PDF Editoru {r.Version.ToString(3)} (máte {InstallInfo.Version}).{notes}\n\nNainstalovat ji teď? Zabere to jen chvilku.",
                "Nová verze PDF Editoru", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.Yes) UpdateNow_Click(this, null);
        }

        private async void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingUpdate == null) return;
            if (Pages.Count > 0 &&
                MessageBox.Show(this, "Aplikace se po aktualizaci restartuje a otevřený dokument se zavře. Neuložené změny se ztratí.\n\nPokračovat?",
                    "Aktualizace", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;
            SetBusy("Stahuji aktualizaci…");
            try
            {
                await Updater.DownloadAndApplyAsync(_pendingUpdate, BusyProgress());
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                SetBusy(null);
                if (MessageBox.Show(this, ex.Message + "\n\nOtevřít stránku ke stažení nové verze?", "Aktualizace se nezdařila",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    OpenInShell(Updater.ReleasesPage);
            }
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var where = Updater.IsInstalledCopy ? "nainstalovaná verze" : "přenosná verze (" + Environment.ProcessPath + ")";
            MessageBox.Show(this,
                $"PDF Editor {InstallInfo.Version}\n{where}\n\nStránka aplikace a nové verze:\n{Updater.ReleasesPage.Replace("/latest", "")}",
                "O aplikaci", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ---------- state helpers ----------

        private void Refresh()
        {
            for (int i = 0; i < Pages.Count; i++) Pages[i].Number = i + 1;
            PageCountText.Text = Pages.Count == 0 ? "" : $"Stránek: {Pages.Count}";
            EmptyHint.Visibility = Pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnSave.IsEnabled = Pages.Count > 0;
            BtnUndo.IsEnabled = _undo.Count > 0;
            Title = _currentPath == null ? "PDF Editor" : $"{Path.GetFileName(_currentPath)} – PDF Editor";
            UpdateSelectionButtons();
        }

        private void UpdateSelectionButtons()
        {
            bool any = PageList.SelectedItems.Count > 0;
            BtnLeft.IsEnabled = BtnRight.IsEnabled = BtnRotL.IsEnabled = BtnRotR.IsEnabled = BtnDelete.IsEnabled = BtnSign.IsEnabled = any;
        }

        private void PageList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

        private List<PageItem> SelectedInOrder() =>
            Pages.Where(p => PageList.SelectedItems.Contains(p)).ToList();

        private void Select(IEnumerable<PageItem> items)
        {
            PageList.SelectedItems.Clear();
            foreach (var it in items) PageList.SelectedItems.Add(it);
            var first = items.FirstOrDefault();
            if (first != null) PageList.ScrollIntoView(first);
        }

        private void PushUndo()
        {
            _undo.Push(Pages.Select(p => (p, p.Rotation, p.Overlays.ToList())).ToList());
            BtnUndo.IsEnabled = true;
        }

        private void Undo()
        {
            if (_undo.Count == 0) return;
            var snap = _undo.Pop();
            Pages.Clear();
            foreach (var (item, rot, ovs) in snap)
            {
                item.Rotation = rot;
                if (!item.Overlays.SequenceEqual(ovs)) item.Overlays = ovs;
                Pages.Add(item);
            }
            Status("Vráceno zpět.");
            Refresh();
        }

        private void Status(string msg) => StatusText.Text = msg;

        private void SetBusy(string text)
        {
            BusyText.Text = text;
            BusyOverlay.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            IsEnabled = text == null;
        }

        private bool IsBusy => BusyOverlay.Visibility == Visibility.Visible;

        private IProgress<string> BusyProgress() => new Progress<string>(s => BusyText.Text = s);

        private BuildOptions CurrentOptions(string ocr = null) => new BuildOptions(
            CompressionLevel.None,
            ImageModeBox.SelectedIndex == 1 ? ImagePageMode.FitImage : ImagePageMode.A4,
            PageNumbersBox.IsChecked == true,
            ocr);

        private static string FormatSize(long bytes) =>
            bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0} kB";

        private int InsertIndexAfterSelection()
        {
            if (PageList.SelectedItems.Count == 0) return Pages.Count;
            return PageList.SelectedItems.Cast<PageItem>().Max(p => Pages.IndexOf(p)) + 1;
        }

        private string BaseName => _currentPath != null ? Path.GetFileNameWithoutExtension(_currentPath) : "dokument";

        private void ShowError(string title, Exception ex) =>
            MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);

        // ---------- adding pages ----------

        public async Task AddFilesAsync(IList<string> files, int insertAt)
        {
            var valid = files.Where(f => File.Exists(f) &&
                (Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || ImageHelper.IsImage(f))).ToList();
            if (valid.Count == 0) { Status("Žádné podporované soubory (PDF, JPG, PNG…)."); return; }

            PushUndo();
            int idx = Math.Clamp(insertAt, 0, Pages.Count);
            var added = new List<PageItem>();
            var errors = new List<string>();

            foreach (var f in valid)
            {
                SourceFile src;
                try { src = SourceFile.Load(f); }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(f)}: {ex.Message}"); continue; }

                if (src.IsPdf)
                {
                    int count;
                    try { count = await Thumbnails.GetPageCountAsync(src); }
                    catch (Exception ex) { errors.Add($"{src.Name}: soubor nelze otevřít ({ex.Message})"); continue; }
                    for (int i = 0; i < count; i++)
                    {
                        var it = new PageItem(src, i);
                        Pages.Insert(idx++, it);
                        added.Add(it);
                    }
                }
                else
                {
                    var it = new PageItem(src, 0);
                    Pages.Insert(idx++, it);
                    added.Add(it);
                }
            }

            if (errors.Count > 0)
                MessageBox.Show(this, string.Join("\n", errors), "Některé soubory nešly načíst", MessageBoxButton.OK, MessageBoxImage.Warning);

            Select(added);
            Status(added.Count > 0 ? $"Přidáno stránek: {added.Count}" : "Nic nebylo přidáno.");
            await LoadThumbnailsAsync(added);
        }

        private static async Task LoadThumbnailsAsync(IEnumerable<PageItem> items)
        {
            foreach (var it in items)
            {
                try { it.Thumbnail = await Thumbnails.RenderAsync(it, 240); }
                catch { /* keep placeholder */ }
            }
        }

        private static string[] PickFiles(string filter, bool multi, string title)
        {
            var dlg = new OpenFileDialog { Filter = filter, Multiselect = multi, Title = title };
            return dlg.ShowDialog() == true ? dlg.FileNames : null;
        }

        private async void Open_Click(object sender, RoutedEventArgs e) => await OpenAsync();

        private async Task OpenAsync()
        {
            var files = PickFiles(PdfFilter, false, "Otevřít PDF");
            if (files == null) return;
            if (Pages.Count > 0 &&
                MessageBox.Show(this, "Zavřít aktuální dokument? Neuložené změny budou ztraceny.", "Otevřít PDF",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;
            Pages.Clear();
            _undo.Clear();
            _currentPath = files[0];
            await AddFilesAsync(files, 0);
            _undo.Clear();
            Refresh();
        }

        private async void AddPdf_Click(object sender, RoutedEventArgs e)
        {
            var files = PickFiles(PdfFilter, true, "Vložit PDF");
            if (files != null) await AddFilesAsync(files, InsertIndexAfterSelection());
        }

        private async void AddImages_Click(object sender, RoutedEventArgs e)
        {
            var files = PickFiles(ImageFilter, true, "Vložit obrázky");
            if (files != null) await AddFilesAsync(files.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList(), InsertIndexAfterSelection());
        }

        private async void AddBlank_Click(object sender, RoutedEventArgs e)
        {
            PushUndo();
            var it = new PageItem(SourceFile.Blank, 0);
            Pages.Insert(InsertIndexAfterSelection(), it);
            Select(new[] { it });
            Status("Vložena prázdná stránka A4.");
            await LoadThumbnailsAsync(new[] { it });
        }

        // ---------- page operations ----------

        private void MoveSelected(int dir)
        {
            var sel = SelectedInOrder();
            if (sel.Count == 0) return;
            PushUndo();
            var ordered = dir < 0 ? sel : Enumerable.Reverse(sel).ToList();
            foreach (var it in ordered)
            {
                int i = Pages.IndexOf(it), j = i + dir;
                if (j < 0 || j >= Pages.Count || sel.Contains(Pages[j])) continue;
                Pages.Move(i, j);
            }
            Select(sel);
        }

        private void MoveLeft_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
        private void MoveRight_Click(object sender, RoutedEventArgs e) => MoveSelected(+1);

        private void Rotate(int deg)
        {
            var sel = SelectedInOrder();
            if (sel.Count == 0) return;
            PushUndo();
            foreach (var it in sel) it.Rotation += deg;
            Status($"Otočeno stránek: {sel.Count}");
        }

        private void RotateLeft_Click(object sender, RoutedEventArgs e) => Rotate(-90);
        private void RotateRight_Click(object sender, RoutedEventArgs e) => Rotate(90);

        private void DeleteSelected()
        {
            var sel = SelectedInOrder();
            if (sel.Count == 0) return;
            PushUndo();
            int first = Pages.IndexOf(sel[0]);
            foreach (var it in sel) Pages.Remove(it);
            if (Pages.Count > 0) Select(new[] { Pages[Math.Min(first, Pages.Count - 1)] });
            Status($"Odebráno stránek: {sel.Count} (Ctrl+Z vrátí zpět)");
        }

        private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();
        private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if ((e.Key == Key.Delete || e.Key == Key.Back) && PageList.IsKeyboardFocusWithin) { DeleteSelected(); e.Handled = true; }
            else if (ctrl && e.Key == Key.Z) { Undo(); e.Handled = true; }
            else if (ctrl && e.Key == Key.S) { e.Handled = true; if (Pages.Count > 0) await SaveAsync(Pages.ToList(), null); }
            else if (ctrl && e.Key == Key.O) { e.Handled = true; await OpenAsync(); }
        }

        private void Tools_Click(object sender, RoutedEventArgs e)
        {
            bool has = Pages.Count > 0, sel = PageList.SelectedItems.Count > 0;
            MiOcr.IsEnabled = MiSplit.IsEnabled = MiExport.IsEnabled = has;
            MiSaveSel.IsEnabled = sel;
            MiRemoveSign.IsEnabled = SelectedInOrder().Any(p => p.HasOverlays);
            ToolsMenu.PlacementTarget = BtnTools;
            ToolsMenu.Placement = PlacementMode.Bottom;
            ToolsMenu.IsOpen = true;
        }

        // ---------- signatures ----------

        private void Sign_Click(object sender, RoutedEventArgs e)
        {
            var target = SelectedInOrder().FirstOrDefault();
            if (target == null)
            {
                MessageBox.Show(this, "Nejdřív klikněte na stránku, kam chcete podpis vložit.", "Podpis", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var pick = new SignatureWindow(this);
            if (pick.ShowDialog() != true) return;
            var place = new PlaceSignatureWindow(this, target, pick.SelectedPng);
            if (place.ShowDialog() != true || place.Result == null) return;
            PushUndo();
            target.Overlays = target.Overlays.Append(place.Result).ToList();
            Status($"Podpis vložen na stranu {target.Number}. Uložte PDF, aby se zapsal do souboru.");
        }

        private void RemoveSignatures_Click(object sender, RoutedEventArgs e)
        {
            var sel = SelectedInOrder().Where(p => p.HasOverlays).ToList();
            if (sel.Count == 0) return;
            PushUndo();
            foreach (var p in sel) p.Overlays = new List<Overlay>();
            Status($"Podpisy odebrány ze stránek: {sel.Count}");
        }

        // ---------- saving ----------

        private string AskSavePath(string suggested, string title)
        {
            var dlg = new SaveFileDialog
            {
                Filter = PdfFilter,
                Title = title,
                FileName = suggested,
                AddExtension = true,
                DefaultExt = ".pdf"
            };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }

        private string AskFolder(string title)
        {
            var dlg = new OpenFolderDialog { Title = title };
            if (_currentPath != null) dlg.InitialDirectory = Path.GetDirectoryName(_currentPath);
            return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
        }

        private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync(Pages.ToList(), null);

        private async void SaveSelected_Click(object sender, RoutedEventArgs e)
        {
            var sel = SelectedInOrder();
            if (sel.Count > 0) await SaveAsync(sel, null, $"{BaseName}_vyber.pdf");
        }

        private async void Ocr_Click(object sender, RoutedEventArgs e)
        {
            if (Pages.Count == 0) return;
            var lang = Dialogs.AskOcrLanguage(this);
            if (lang != null) await SaveAsync(Pages.ToList(), lang, $"{BaseName}_ocr.pdf");
        }

        private async Task SaveAsync(List<PageItem> pages, string ocrLang, string suggested = null)
        {
            suggested ??= _currentPath != null ? BaseName + "_upraveno.pdf" : "dokument.pdf";
            var path = AskSavePath(suggested, ocrLang != null ? "Uložit PDF s rozpoznaným textem" : "Uložit PDF");
            if (path == null) return;

            var specs = pages.Select(PdfBuilder.Spec).ToList();
            var opts = CurrentOptions(ocrLang);
            SetBusy(opts.Compression == CompressionLevel.None ? "Ukládám…" : "Komprimuji a ukládám…");
            var progress = BusyProgress();
            try
            {
                var r = await PdfBuilder.RunSta(() => PdfBuilder.Build(specs, path, opts, progress));
                var msg = $"Uloženo: {Path.GetFileName(path)} ({FormatSize(r.Size)}, {specs.Count} str.)";
                if (opts.Compression != CompressionLevel.None) msg += $" – zmenšeno obrázků: {r.ImagesCompressed}";
                if (ocrLang != null) msg += $" – rozpoznáno slov: {OcrService.LastWordCount}";
                Status(msg);
                if (ocrLang != null)
                {
                    SetBusy(null);
                    AskOpen(path, OcrService.LastWordCount > 0
                        ? $"Hotovo. Rozpoznáno {OcrService.LastWordCount} slov.\nV uloženém PDF teď můžete hledat text (Ctrl+F) a kopírovat ho."
                        : "Na stránkách se nepodařilo rozpoznat žádný text.");
                }
            }
            catch (Exception ex) { ShowError("Uložení se nezdařilo", ex); }
            finally { SetBusy(null); }
        }

        private async void Split_Click(object sender, RoutedEventArgs e)
        {
            if (Pages.Count == 0) return;
            var groups = Dialogs.AskSplit(this, Pages.Count);
            if (groups == null) return;
            var folder = AskFolder("Vyberte složku pro rozdělené soubory");
            if (folder == null) return;

            var all = Pages.Select(PdfBuilder.Spec).ToList();
            var opts = CurrentOptions();
            var baseName = BaseName;
            SetBusy("Rozděluji PDF…");
            var progress = BusyProgress();
            try
            {
                int digits = groups.Count.ToString().Length;
                var names = await PdfBuilder.RunSta(() =>
                {
                    var list = new List<string>();
                    for (int g = 0; g < groups.Count; g++)
                    {
                        progress.Report($"Ukládám soubor {g + 1} z {groups.Count}…");
                        var specs = groups[g].Select(i => all[i]).ToList();
                        var name = $"{baseName}_{(g + 1).ToString().PadLeft(Math.Max(2, digits), '0')}.pdf";
                        PdfBuilder.Build(specs, Path.Combine(folder, name), opts);
                        list.Add(name);
                    }
                    return list;
                });
                SetBusy(null);
                Status($"Rozděleno do {names.Count} souborů ve složce {folder}");
                if (MessageBox.Show(this, $"Vytvořeno {names.Count} souborů:\n{string.Join("\n", names.Take(12))}{(names.Count > 12 ? "\n…" : "")}\n\nOtevřít složku?",
                        "Hotovo", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenInShell(folder);
            }
            catch (Exception ex) { ShowError("Rozdělení se nezdařilo", ex); }
            finally { SetBusy(null); }
        }

        private async void Export_Click(object sender, RoutedEventArgs e)
        {
            if (Pages.Count == 0) return;
            var choice = Dialogs.AskExport(this, PageList.SelectedItems.Count);
            if (choice == null) return;
            var folder = AskFolder("Vyberte složku pro obrázky");
            if (folder == null) return;

            var pages = choice.SelectedOnly ? SelectedInOrder() : Pages.ToList();
            var specs = pages.Select(PdfBuilder.Spec).ToList();
            var opts = CurrentOptions() with { Compression = CompressionLevel.None };
            var baseName = BaseName;
            SetBusy("Exportuji obrázky…");
            var progress = BusyProgress();
            try
            {
                int n = await PdfBuilder.RunSta(() =>
                {
                    var pdf = PdfBuilder.BuildBytes(specs, opts, progress, out _);
                    return Exporter.ExportImages(pdf, folder, baseName, choice.Png, choice.Dpi, progress);
                });
                SetBusy(null);
                Status($"Exportováno obrázků: {n} do složky {folder}");
                if (MessageBox.Show(this, $"Uloženo {n} obrázků.\n\nOtevřít složku?", "Hotovo",
                        MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenInShell(folder);
            }
            catch (Exception ex) { ShowError("Export se nezdařil", ex); }
            finally { SetBusy(null); }
        }

        private async void ImagesToPdf_Click(object sender, RoutedEventArgs e)
        {
            var files = PickFiles(ImageFilter, true, "Vyberte obrázky pro převod na PDF");
            if (files == null) return;
            var sorted = files.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
            var path = AskSavePath(Path.GetFileNameWithoutExtension(sorted[0]) + ".pdf", "Uložit PDF z obrázků");
            if (path == null) return;

            var opts = CurrentOptions();
            SetBusy("Převádím obrázky na PDF…");
            try
            {
                var r = await PdfBuilder.RunSta(() =>
                {
                    var specs = sorted.Select(f => new PdfBuilder.PageSpec(SourceFile.Load(f), 0, 0)).ToList();
                    return PdfBuilder.Build(specs, path, opts);
                });
                SetBusy(null);
                Status($"Vytvořeno: {Path.GetFileName(path)} ({FormatSize(r.Size)}, {sorted.Count} str.)");
                AskOpen(path, $"PDF bylo vytvořeno ({sorted.Count} str., {FormatSize(r.Size)}).");
            }
            catch (Exception ex) { ShowError("Převod se nezdařil", ex); }
            finally { SetBusy(null); }
        }

        private CompressionLevel _lastLevel = CompressionLevel.Medium;

        /// <summary>
        /// Size of the open document as the user knows it: the original file size when the pages are
        /// exactly one unmodified PDF, otherwise the size of a plain (uncompressed) save.
        /// </summary>
        private static long OriginalSize(List<PdfBuilder.PageSpec> specs, BuildOptions opts)
        {
            var src = specs.Select(s => s.Source).Distinct().ToList();
            if (src.Count == 1 && src[0].IsPdf && !opts.PageNumbers &&
                specs.Select((s, i) => s.PageIndex == i && s.Rotation == 0 && (s.Overlays == null || s.Overlays.Count == 0)).All(x => x))
            {
                try
                {
                    using var probe = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(src[0].Data), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    if (probe.PageCount == specs.Count) return src[0].Data.Length;
                }
                catch { }
            }
            return PdfBuilder.BuildBytes(specs, opts, null, out _).LongLength;
        }

        private async void Compress_Click(object sender, RoutedEventArgs e)
        {
            string fileFromDisk = null;
            while (true)
            {
                var choice = Dialogs.AskCompress(this, Pages.Count, _currentPath != null ? Path.GetFileName(_currentPath) : "neuložený", _lastLevel);
                if (choice == null) return;
                _lastLevel = choice.Level;

                List<PdfBuilder.PageSpec> specs;
                string baseName;
                if (choice.UseCurrent)
                {
                    specs = Pages.Select(PdfBuilder.Spec).ToList();
                    baseName = BaseName;
                }
                else
                {
                    if (fileFromDisk == null)
                    {
                        var files = PickFiles(PdfFilter, false, "Vyberte PDF ke kompresi");
                        if (files == null) return;
                        fileFromDisk = files[0];
                    }
                    try { specs = PdfBuilder.SpecsForFile(fileFromDisk); }
                    catch (Exception ex) { ShowError("Komprese se nezdařila", ex); fileFromDisk = null; continue; }
                    baseName = Path.GetFileNameWithoutExtension(fileFromDisk);
                }

                string ocrLang = null;
                if (choice.Ocr)
                {
                    var langs = OcrService.Languages();
                    ocrLang = langs.FirstOrDefault(l => l.Tag.StartsWith("cs", StringComparison.OrdinalIgnoreCase)).Tag ?? langs.FirstOrDefault().Tag;
                }
                var plain = choice.UseCurrent ? CurrentOptions() : new BuildOptions();
                var opts = plain with { Compression = choice.Level, OcrLanguage = ocrLang };
                var diskFile = fileFromDisk;

                SetBusy("Komprimuji…");
                var progress = BusyProgress();
                long before;
                byte[] result;
                try
                {
                    (before, result) = await PdfBuilder.RunSta(() =>
                    {
                        long b = diskFile != null && !choice.UseCurrent ? new FileInfo(diskFile).Length : OriginalSize(specs, plain);
                        return (b, PdfBuilder.BuildBytes(specs, opts, progress, out _));
                    });
                }
                catch (Exception ex) { SetBusy(null); ShowError("Komprese se nezdařila", ex); return; }
                SetBusy(null);

                var action = Dialogs.ShowCompressResult(this, before, result.LongLength, choice.Level);
                if (action == Dialogs.CompressResultAction.TryAgain) continue;
                if (action == Dialogs.CompressResultAction.Cancel) return;

                var path = AskSavePath(baseName + "_zmenseno.pdf", "Uložit zmenšené PDF");
                if (path == null) return;
                try
                {
                    PdfBuilder.WriteAtomic(path, result);
                    Status($"Komprimováno: {FormatSize(before)} → {FormatSize(result.LongLength)} – uloženo {Path.GetFileName(path)}");
                    AskOpen(path, $"Zmenšené PDF bylo uloženo ({FormatSize(result.LongLength)}).");
                }
                catch (Exception ex) { ShowError("Uložení se nezdařilo", ex); }
                return;
            }
        }

        private static void OpenInShell(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
        }

        private void AskOpen(string path, string message)
        {
            if (MessageBox.Show(this, message + "\n\nOtevřít výsledný soubor?", "Hotovo",
                    MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                OpenInShell(path);
        }

        // ---------- preview ----------

        private void PreviewSelected_Click(object sender, RoutedEventArgs e)
        {
            var it = SelectedInOrder().FirstOrDefault();
            if (it != null) ShowPreview(it);
        }

        private async void ShowPreview(PageItem item)
        {
            var grid = new Grid { LayoutTransform = new RotateTransform(item.Rotation) };
            var img = new Image { Stretch = Stretch.None };
            var over = new Image { Stretch = Stretch.Fill, Source = item.OverlayImage };
            grid.Children.Add(img);
            grid.Children.Add(over);
            var w = new Window
            {
                Title = $"Náhled – strana {item.Number} ({item.Caption})",
                Width = 900, Height = 1000,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
                Content = new Viewbox { Child = new Border { Child = grid, Background = Brushes.White }, Margin = new Thickness(16), Stretch = Stretch.Uniform }
            };
            w.KeyDown += (_, a) => { if (a.Key == Key.Escape) w.Close(); };
            w.Show();
            try { img.Source = await Thumbnails.RenderAsync(item, 1600); } catch { }
        }

        // ---------- drag & drop ----------

        private Point _dragStart;
        private PageItem _pressedItem;
        private PageItem _deferredSelect;

        private static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && d is not T)
                d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        private static PageItem ItemFrom(object source) =>
            FindParent<ListBoxItem>(source as DependencyObject)?.DataContext as PageItem;

        private void PageList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = e.GetPosition(null);
            _pressedItem = ItemFrom(e.OriginalSource);
            _deferredSelect = null;

            if (_pressedItem != null && e.ClickCount == 2)
            {
                ShowPreview(_pressedItem);
                e.Handled = true;
                return;
            }
            // Keep a multi-selection intact so it can be dragged as a group.
            if (_pressedItem != null && PageList.SelectedItems.Count > 1 &&
                PageList.SelectedItems.Contains(_pressedItem) && Keyboard.Modifiers == ModifierKeys.None)
            {
                _deferredSelect = _pressedItem;
                e.Handled = true;
                PageList.Focus();
            }
        }

        private void PageList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_deferredSelect != null)
            {
                PageList.SelectedItems.Clear();
                PageList.SelectedItem = _deferredSelect;
            }
            _deferredSelect = null;
            _pressedItem = null;
        }

        private void PageList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _pressedItem == null) return;
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            if (!PageList.SelectedItems.Contains(_pressedItem))
            {
                PageList.SelectedItems.Clear();
                PageList.SelectedItem = _pressedItem;
            }
            var items = SelectedInOrder();
            _deferredSelect = null;
            _pressedItem = null;
            var data = new DataObject(DragFormat, items);
            DragDrop.DoDragDrop(PageList, data, DragDropEffects.Move);
            ClearDropMarkers();
        }

        private (int index, ListBoxItem container, bool after) DropTarget(DragEventArgs e)
        {
            var lbi = FindParent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (lbi?.DataContext is not PageItem item) return (Pages.Count, null, false);
            bool after = e.GetPosition(lbi).X > lbi.ActualWidth / 2;
            int idx = Pages.IndexOf(item);
            return (after ? idx + 1 : idx, lbi, after);
        }

        private void ClearDropMarkers()
        {
            foreach (var p in Pages)
                if (PageList.ItemContainerGenerator.ContainerFromItem(p) is ListBoxItem c && c.Tag != null) c.Tag = null;
        }

        private void PageList_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DragFormat)) e.Effects = DragDropEffects.Move;
            else if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
            else e.Effects = DragDropEffects.None;

            ClearDropMarkers();
            var (_, container, after) = DropTarget(e);
            if (container != null) container.Tag = after ? "R" : "L";

            var sv = FindChild<ScrollViewer>(PageList);
            if (sv != null)
            {
                var y = e.GetPosition(PageList).Y;
                if (y < 50) sv.LineUp();
                else if (y > PageList.ActualHeight - 50) sv.LineDown();
            }
            e.Handled = true;
        }

        private void PageList_DragLeave(object sender, DragEventArgs e) => ClearDropMarkers();

        private async void PageList_Drop(object sender, DragEventArgs e)
        {
            ClearDropMarkers();
            var (target, _, _) = DropTarget(e);

            if (e.Data.GetData(DragFormat) is List<PageItem> items && items.Count > 0)
            {
                int before = items.Count(it => Pages.IndexOf(it) < target);
                target -= before;
                PushUndo();
                foreach (var it in items) Pages.Remove(it);
                for (int i = 0; i < items.Count; i++) Pages.Insert(Math.Min(target + i, Pages.Count), items[i]);
                Select(items);
                Status("Pořadí stránek změněno.");
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var list = files.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (Pages.Count == 0 && list.Count(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) == 1)
                    _currentPath = list.First(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
                await AddFilesAsync(list, target);
                Refresh();
            }
        }

        private static T FindChild<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is T t) return t;
                var r = FindChild<T>(c);
                if (r != null) return r;
            }
            return null;
        }
    }
}
