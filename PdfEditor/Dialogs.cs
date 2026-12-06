using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PdfEditor
{
    /// <summary>Small option dialogs built in code.</summary>
    public static class Dialogs
    {
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));

        /// <summary>Creates a dialog with content + OK/Cancel; returns true when confirmed and validate() passes.</summary>
        public static bool Show(Window owner, string title, string okText, UIElement content, Func<string> validate = null)
        {
            var w = new Window
            {
                Title = title,
                Owner = owner,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                Background = Brushes.White
            };
            var ok = new Button { Content = okText, IsDefault = true, Style = (Style)Application.Current.Resources["PrimaryButton"], Padding = new Thickness(18, 8, 18, 8) };
            var cancel = new Button { Content = "Zrušit", IsCancel = true, Style = (Style)Application.Current.Resources["ToolButton"], Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (_, _) =>
            {
                var err = validate?.Invoke();
                if (err != null) { MessageBox.Show(w, err, title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                w.DialogResult = true;
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var root = new StackPanel { Margin = new Thickness(22), MinWidth = 380 };
            root.Children.Add(content);
            root.Children.Add(buttons);
            w.Content = root;
            return w.ShowDialog() == true;
        }

        public static TextBlock Heading(string text) => new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6) };
        public static TextBlock Hint(string text) => new TextBlock { Text = text, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(0, 4, 0, 0) };

        // ---------- split ----------

        /// <summary>Asks how to split; returns groups of 0-based page indexes, or null.</summary>
        public static List<List<int>> AskSplit(Window owner, int pageCount)
        {
            var rbEach = new RadioButton { Content = "Každou stránku do samostatného souboru", IsChecked = true, GroupName = "s", Margin = new Thickness(0, 3, 0, 3) };
            var rbN = new RadioButton { Content = "Po určitém počtu stránek:", GroupName = "s", Margin = new Thickness(0, 3, 0, 3) };
            var tbN = new TextBox { Text = "2", Width = 60, Margin = new Thickness(24, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
            var rbR = new RadioButton { Content = "Podle rozsahů (každý rozsah = jeden soubor):", GroupName = "s", Margin = new Thickness(0, 3, 0, 3) };
            var tbR = new TextBox { Text = pageCount > 1 ? $"1-{Math.Max(1, pageCount / 2)}, {pageCount / 2 + 1}-{pageCount}" : "1", Width = 300, Margin = new Thickness(24, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            tbN.GotFocus += (_, _) => rbN.IsChecked = true;
            tbR.GotFocus += (_, _) => rbR.IsChecked = true;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = $"Dokument má {pageCount} stran. Jak ho rozdělit?" });
            panel.Children.Add(Heading("Způsob rozdělení"));
            panel.Children.Add(rbEach);
            panel.Children.Add(rbN);
            panel.Children.Add(tbN);
            panel.Children.Add(rbR);
            panel.Children.Add(tbR);
            panel.Children.Add(Hint("Příklad rozsahů: 1-3, 4, 5-10. Soubory se uloží do složky, kterou vyberete v dalším kroku."));

            List<List<int>> groups = null;
            string Validate()
            {
                if (rbEach.IsChecked == true)
                {
                    groups = Enumerable.Range(0, pageCount).Select(i => new List<int> { i }).ToList();
                    return null;
                }
                if (rbN.IsChecked == true)
                {
                    if (!int.TryParse(tbN.Text.Trim(), out int n) || n < 1) return "Zadejte kladný počet stránek.";
                    groups = Enumerable.Range(0, pageCount).GroupBy(i => i / n).Select(g => g.ToList()).ToList();
                    return null;
                }
                groups = ParseRanges(tbR.Text, pageCount, out var err);
                return err;
            }
            return Show(owner, "Rozdělit PDF", "Pokračovat", panel, Validate) ? groups : null;
        }

        public static List<List<int>> ParseRanges(string text, int pageCount, out string error)
        {
            error = null;
            var groups = new List<List<int>>();
            foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim().Replace('–', '-');
                var bits = p.Split('-');
                if (bits.Length > 2 || !int.TryParse(bits[0].Trim(), out int a) ||
                    (bits.Length == 2 && !int.TryParse(bits[1].Trim(), out _)))
                {
                    error = $"Nerozumím rozsahu „{p}“. Použijte např. 1-3, 5.";
                    return null;
                }
                int b = bits.Length == 2 ? int.Parse(bits[1].Trim()) : a;
                if (a < 1 || b < 1 || a > pageCount || b > pageCount)
                {
                    error = $"Rozsah „{p}“ je mimo dokument (stránky 1–{pageCount}).";
                    return null;
                }
                groups.Add(a <= b ? Enumerable.Range(a - 1, b - a + 1).ToList() : Enumerable.Range(b - 1, a - b + 1).Reverse().ToList());
            }
            if (groups.Count == 0) error = "Zadejte alespoň jeden rozsah.";
            return error == null ? groups : null;
        }

        // ---------- export ----------

        public sealed record ExportChoice(bool Png, int Dpi, bool SelectedOnly);

        public static ExportChoice AskExport(Window owner, int selectedCount)
        {
            var rbJpg = new RadioButton { Content = "JPG (menší soubory, vhodné pro fotky a skeny)", IsChecked = true, GroupName = "f", Margin = new Thickness(0, 3, 0, 3) };
            var rbPng = new RadioButton { Content = "PNG (bezeztrátové, vhodné pro text a grafiku)", GroupName = "f", Margin = new Thickness(0, 3, 0, 3) };
            var dpi = new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left, SelectedIndex = 1 };
            foreach (var s in new[] { "96 DPI (náhled, obrazovka)", "150 DPI (běžné použití)", "200 DPI (dobrá kvalita)", "300 DPI (tisk)" }) dpi.Items.Add(s);
            var rbAll = new RadioButton { Content = "Všechny stránky", IsChecked = selectedCount == 0, GroupName = "r", Margin = new Thickness(0, 3, 0, 3) };
            var rbSel = new RadioButton { Content = $"Jen vybrané stránky ({selectedCount})", IsChecked = selectedCount > 0, IsEnabled = selectedCount > 0, GroupName = "r", Margin = new Thickness(0, 3, 0, 3) };

            var panel = new StackPanel();
            panel.Children.Add(Heading("Formát"));
            panel.Children.Add(rbJpg);
            panel.Children.Add(rbPng);
            panel.Children.Add(Heading("Rozlišení"));
            panel.Children.Add(dpi);
            panel.Children.Add(Heading("Stránky"));
            panel.Children.Add(rbAll);
            panel.Children.Add(rbSel);

            if (!Show(owner, "Exportovat jako obrázky", "Pokračovat", panel)) return null;
            int[] dpis = { 96, 150, 200, 300 };
            return new ExportChoice(rbPng.IsChecked == true, dpis[Math.Max(0, dpi.SelectedIndex)], rbSel.IsChecked == true);
        }

        // ---------- compression ----------

        public sealed record CompressChoice(bool UseCurrent, CompressionLevel Level, bool Ocr);

        private static UIElement LevelOption(RadioButton rb, string title, string desc)
        {
            rb.Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = desc, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 400 }
                }
            };
            rb.Margin = new Thickness(0, 4, 0, 4);
            rb.GroupName = "lvl";
            return rb;
        }

        public static CompressChoice AskCompress(Window owner, int currentPages, string currentName, CompressionLevel last)
        {
            var rbCur = new RadioButton
            {
                Content = currentPages > 0 ? $"Otevřený dokument ({currentName}, {currentPages} str.)" : "Otevřený dokument (žádný není otevřený)",
                IsChecked = currentPages > 0, IsEnabled = currentPages > 0, GroupName = "src", Margin = new Thickness(0, 3, 0, 3)
            };
            var rbFile = new RadioButton { Content = "Vybrat PDF soubor z disku…", IsChecked = currentPages == 0, GroupName = "src", Margin = new Thickness(0, 3, 0, 3) };

            var rbLow = new RadioButton();
            var rbMed = new RadioButton();
            var rbHigh = new RadioButton();
            var rbMax = new RadioButton();
            var cbOcr = new CheckBox { Content = "Rozpoznat text (OCR), aby v něm šlo dál vyhledávat a kopírovat", Margin = new Thickness(24, 2, 0, 0), IsEnabled = false };
            rbMax.Checked += (_, _) => cbOcr.IsEnabled = true;
            rbMax.Unchecked += (_, _) => cbOcr.IsEnabled = false;
            var map = new Dictionary<CompressionLevel, RadioButton>
            {
                [CompressionLevel.Low] = rbLow, [CompressionLevel.Medium] = rbMed,
                [CompressionLevel.High] = rbHigh, [CompressionLevel.Max] = rbMax
            };
            (map.TryGetValue(last, out var pre) ? pre : rbMed).IsChecked = true;

            var panel = new StackPanel();
            panel.Children.Add(Heading("Co zmenšit"));
            panel.Children.Add(rbCur);
            panel.Children.Add(rbFile);
            panel.Children.Add(Heading("Jak moc"));
            panel.Children.Add(LevelOption(rbLow, "Mírně", "Obrázky zůstanou skoro beze změny (200 DPI). Malá úspora."));
            panel.Children.Add(LevelOption(rbMed, "Středně", "Dobrá kvalita na obrazovce i pro tisk (150 DPI). Doporučeno."));
            panel.Children.Add(LevelOption(rbHigh, "Hodně", "Obrázky v nižší kvalitě (100 DPI). Text zůstane ostrý."));
            panel.Children.Add(LevelOption(rbMax, "Maximálně",
                "Celé stránky se převedou na obrázky. Zmenší i soubory, na které ostatní úrovně nestačí, ale text už nepůjde označit (pokud nezapnete OCR)."));
            panel.Children.Add(cbOcr);
            panel.Children.Add(Hint("Výslednou velikost uvidíte ještě před uložením."));

            if (!Show(owner, "Komprimovat PDF", "Zmenšit", panel)) return null;
            var level = map.First(kv => kv.Value.IsChecked == true).Key;
            return new CompressChoice(rbCur.IsChecked == true, level, level == CompressionLevel.Max && cbOcr.IsChecked == true);
        }

        public enum CompressResultAction { Save, TryAgain, Cancel }

        public static CompressResultAction ShowCompressResult(Window owner, long before, long after, CompressionLevel level)
        {
            double pct = before > 0 ? 100.0 * (before - after) / before : 0;
            string Fmt(long b) => b >= 1024 * 1024 ? $"{b / 1024.0 / 1024.0:0.0} MB" : $"{b / 1024.0:0} kB";

            var w = new Window
            {
                Title = "Výsledek komprese", Owner = owner, SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, FontFamily = new FontFamily("Segoe UI"), FontSize = 13, Background = Brushes.White
            };
            var result = CompressResultAction.Cancel;
            var panel = new StackPanel { Margin = new Thickness(24), MinWidth = 380 };
            panel.Children.Add(new TextBlock { Text = $"{Fmt(before)}  →  {Fmt(after)}", FontSize = 22, FontWeight = FontWeights.SemiBold });
            bool good = pct >= 10;
            panel.Children.Add(new TextBlock
            {
                Text = pct > 0 ? $"Ušetřeno {pct:0} %" : "Soubor se nezmenšil.",
                Foreground = new SolidColorBrush(good ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0xB4, 0x53, 0x09)),
                FontSize = 15, Margin = new Thickness(0, 4, 0, 0)
            });
            if (!good)
                panel.Children.Add(Hint(level == CompressionLevel.Max
                    ? "Tento soubor obsahuje hlavně text nebo vektorovou grafiku (např. výkresy, grafy), která je už uložená úsporně. Převod na obrázky tu nepomůže a víc ho zmenšit nejde."
                    : level == CompressionLevel.High
                        ? "Úspora je malá – soubor zřejmě nemá velké obrázky. Můžete zkusit „Maximálně“ (pomáhá u skenů a fotek)."
                        : "Úspora je malá. Zkuste silnější úroveň („Hodně“ nebo „Maximálně“)."));
            if (after >= before && before > 0)
                panel.Children.Add(Hint("Výsledek by byl větší než původní soubor, proto ho nejde uložit."));

            var tool = (Style)Application.Current.Resources["ToolButton"];
            var primary = (Style)Application.Current.Resources["PrimaryButton"];
            var save = new Button { Content = "Uložit…", Style = primary, Padding = new Thickness(18, 8, 18, 8), IsDefault = true, IsEnabled = after < before || before == 0 };
            var again = new Button { Content = "Zkusit jinou úroveň", Style = tool, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0) };
            var cancel = new Button { Content = "Zrušit", Style = tool, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            save.Click += (_, _) => { result = CompressResultAction.Save; w.Close(); };
            again.Click += (_, _) => { result = CompressResultAction.TryAgain; w.Close(); };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            buttons.Children.Add(save); buttons.Children.Add(again); buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            w.Content = panel;
            w.ShowDialog();
            return result;
        }

        // ---------- OCR ----------

        public static string AskOcrLanguage(Window owner)
        {
            var langs = OcrService.Languages();
            if (langs.Count == 0)
            {
                MessageBox.Show(owner,
                    "Ve Windows není nainstalovaný žádný jazyk pro rozpoznávání textu.\n\n" +
                    "Přidáte ho v Nastavení → Čas a jazyk → Jazyk a oblast → u jazyka Čeština „…“ → Možnosti jazyka → Optické rozpoznávání znaků.",
                    "Rozpoznání textu (OCR)", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var l in langs) combo.Items.Add(l.Name);
            int cs = langs.ToList().FindIndex(l => l.Tag.StartsWith("cs", StringComparison.OrdinalIgnoreCase));
            combo.SelectedIndex = cs >= 0 ? cs : 0;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = "Aplikace rozpozná text na stránkách (např. ve skenech) a uloží PDF, ve kterém půjde text vyhledávat (Ctrl+F) a kopírovat. Vzhled stránek se nezmění.",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 380
            });
            panel.Children.Add(Heading("Jazyk dokumentu"));
            panel.Children.Add(combo);
            panel.Children.Add(Hint("Rozpoznávání probíhá přímo ve Windows, nic se neodesílá na internet. Zabere zhruba 1–2 sekundy na stránku."));
            return Show(owner, "Rozpoznat text (OCR)", "Pokračovat", panel) ? langs[combo.SelectedIndex].Tag : null;
        }
    }
}
