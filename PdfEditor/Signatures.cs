using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace PdfEditor
{
    /// <summary>Saved signatures live as PNG files in %AppData%\PdfEditor\Podpisy.</summary>
    public static class SignatureStore
    {
        public static string Folder
        {
            get
            {
                var f = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PdfEditor", "Podpisy");
                Directory.CreateDirectory(f);
                return f;
            }
        }

        public static List<string> List() =>
            Directory.GetFiles(Folder, "*.png").OrderByDescending(File.GetCreationTimeUtc).ToList();

        public static string Save(byte[] png)
        {
            var path = System.IO.Path.Combine(Folder, $"podpis_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            File.WriteAllBytes(path, png);
            return path;
        }

        public static byte[] EncodePng(BitmapSource b)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(b));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        /// <summary>Turns a photo/scan of a signature on paper into a transparent PNG.</summary>
        public static byte[] FromPhoto(byte[] data)
        {
            BitmapSource src = ImageHelper.LoadImage(data, 0);
            if (src.PixelWidth > 1600)
            {
                double s = 1600.0 / src.PixelWidth;
                src = new TransformedBitmap(src, new ScaleTransform(s, s));
            }
            src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            src.CopyPixels(px, stride, 0);

            // paper brightness = a high percentile of luminance, so shadows on the photo matter less
            var lums = new int[256];
            for (int i = 0; i < px.Length; i += 4) lums[(px[i + 2] * 299 + px[i + 1] * 587 + px[i] * 114) / 1000]++;
            int target = (int)(w * h * 0.6), acc = 0, paper = 255;
            for (int l = 0; l < 256; l++) { acc += lums[l]; if (acc >= target) { paper = l; break; } }
            double cut = paper * 0.78;

            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * stride + x * 4;
                    int lum = (px[i + 2] * 299 + px[i + 1] * 587 + px[i] * 114) / 1000;
                    if (lum >= cut) { px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0; continue; }
                    double a = Math.Min(1.0, (cut - lum) / (cut * 0.45));
                    byte alpha = (byte)(a * 255);
                    // premultiplied-free BGRA: darken ink slightly for a crisp look
                    px[i] = (byte)(px[i] * 0.6); px[i + 1] = (byte)(px[i + 1] * 0.6); px[i + 2] = (byte)(px[i + 2] * 0.6);
                    px[i + 3] = alpha;
                    if (alpha > 40) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
                }
            if (maxX < 0) throw new InvalidOperationException("Na obrázku se nepodařilo najít podpis. Zkuste fotku tmavého podpisu na bílém papíře.");

            var full = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            int pad = 6;
            var rect = new Int32Rect(Math.Max(0, minX - pad), Math.Max(0, minY - pad), 0, 0);
            rect.Width = Math.Min(w - rect.X, maxX - minX + 1 + 2 * pad);
            rect.Height = Math.Min(h - rect.Y, maxY - minY + 1 + 2 * pad);
            return EncodePng(new CroppedBitmap(full, rect));
        }
    }

    /// <summary>Lists saved signatures and lets the user create new ones.</summary>
    public sealed class SignatureWindow : Window
    {
        private readonly ListBox _list = new ListBox();
        public byte[] SelectedPng { get; private set; }

        public SignatureWindow(Window owner)
        {
            Title = "Podpis";
            Owner = owner;
            Width = 640; Height = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            Background = Brushes.White;

            var tool = (Style)Application.Current.Resources["ToolButton"];
            var primary = (Style)Application.Current.Resources["PrimaryButton"];

            _list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            _list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
            _list.BorderThickness = new Thickness(1);
            _list.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
            _list.Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xFA, 0xFB));
            _list.MouseDoubleClick += (_, _) => Use();

            var draw = new Button { Content = "✎  Nakreslit podpis…", Style = tool, Padding = new Thickness(12, 8, 12, 8) };
            var load = new Button { Content = "🖼  Načíst z fotky / obrázku…", Style = tool, Padding = new Thickness(12, 8, 12, 8) };
            var del = new Button { Content = "Smazat vybraný", Style = tool, Padding = new Thickness(12, 8, 12, 8), Foreground = Brushes.Firebrick };
            var use = new Button { Content = "Umístit na stránku", Style = primary, Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
            var cancel = new Button { Content = "Zavřít", Style = tool, Padding = new Thickness(14, 8, 14, 8), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };

            draw.Click += (_, _) =>
            {
                var dw = new DrawSignatureWindow(this);
                if (dw.ShowDialog() == true) { SignatureStore.Save(dw.Png); Reload(); _list.SelectedIndex = 0; }
            };
            load.Click += (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = "Obrázky (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp", Title = "Fotka podpisu na bílém papíře" };
                if (dlg.ShowDialog(this) != true) return;
                try
                {
                    SignatureStore.Save(SignatureStore.FromPhoto(File.ReadAllBytes(dlg.FileName)));
                    Reload();
                    _list.SelectedIndex = 0;
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Načtení podpisu", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            del.Click += (_, _) =>
            {
                if (_list.SelectedItem is not FrameworkElement fe || fe.Tag is not string path) return;
                if (MessageBox.Show(this, "Smazat tento uložený podpis?", "Smazat", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try { File.Delete(path); } catch { }
                Reload();
            };
            use.Click += (_, _) => Use();

            var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            top.Children.Add(draw); top.Children.Add(load); top.Children.Add(del);
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            bottom.Children.Add(use); bottom.Children.Add(cancel);

            var root = new DockPanel { Margin = new Thickness(16) };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            var hint = Dialogs.Hint("Vyberte uložený podpis, nebo vytvořte nový. Podpisy se ukládají jen v tomto počítači.");
            DockPanel.SetDock(hint, Dock.Bottom);
            root.Children.Add(hint);
            root.Children.Add(_list);
            Content = root;
            Reload();
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        }

        private void Reload()
        {
            _list.Items.Clear();
            foreach (var path in SignatureStore.List())
            {
                try
                {
                    var img = new Image { Source = ImageHelper.LoadImage(File.ReadAllBytes(path), 0), Stretch = Stretch.Uniform, Width = 170, Height = 70 };
                    _list.Items.Add(new Border { Child = img, Background = Brushes.White, Padding = new Thickness(8), Margin = new Thickness(4), Tag = path });
                }
                catch { /* skip broken file */ }
            }
            if (_list.Items.Count == 0)
                _list.Items.Add(new TextBlock { Text = "Zatím nemáte uložený žádný podpis.", Foreground = Brushes.Gray, Margin = new Thickness(12), IsEnabled = false });
        }

        private void Use()
        {
            if (_list.SelectedItem is not FrameworkElement fe || fe.Tag is not string path)
            {
                MessageBox.Show(this, "Nejdřív vyberte nebo vytvořte podpis.", "Podpis", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SelectedPng = File.ReadAllBytes(path);
            DialogResult = true;
        }
    }

    /// <summary>Draw a signature with the mouse, pen or finger.</summary>
    public sealed class DrawSignatureWindow : Window
    {
        public byte[] Png { get; private set; }

        public DrawSignatureWindow(Window owner)
        {
            Title = "Nakreslit podpis";
            Owner = owner;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            Background = Brushes.White;

            var attrs = new DrawingAttributes { Color = Color.FromRgb(0x0B, 0x1F, 0x66), Width = 3, Height = 3, FitToCurve = true, IgnorePressure = false };
            var ink = new InkCanvas { Width = 640, Height = 240, Background = Brushes.White, DefaultDrawingAttributes = attrs, Cursor = Cursors.Pen };
            var line = new Line { X1 = 30, X2 = 610, Y1 = 190, Y2 = 190, Stroke = Brushes.LightGray, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 4 }, IsHitTestVisible = false };
            var area = new Grid();
            area.Children.Add(ink);
            area.Children.Add(line);
            var frame = new Border { Child = area, BorderBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) };

            var tool = (Style)Application.Current.Resources["ToolButton"];
            var primary = (Style)Application.Current.Resources["PrimaryButton"];
            var blue = new RadioButton { Content = "Modrá", IsChecked = true, GroupName = "c", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var black = new RadioButton { Content = "Černá", GroupName = "c", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            void SetColor(Color c)
            {
                attrs.Color = c;
                foreach (var s in ink.Strokes) s.DrawingAttributes.Color = c;
            }
            blue.Checked += (_, _) => SetColor(Color.FromRgb(0x0B, 0x1F, 0x66));
            black.Checked += (_, _) => SetColor(Colors.Black);

            var clear = new Button { Content = "Vymazat", Style = tool, Padding = new Thickness(12, 8, 12, 8) };
            clear.Click += (_, _) => ink.Strokes.Clear();
            var save = new Button { Content = "Uložit podpis", Style = primary, Padding = new Thickness(18, 8, 18, 8), IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
            var cancel = new Button { Content = "Zrušit", Style = tool, Padding = new Thickness(14, 8, 14, 8), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            save.Click += (_, _) =>
            {
                if (ink.Strokes.Count == 0) { MessageBox.Show(this, "Nejdřív se podepište do bílé plochy.", Title); return; }
                Png = Render(ink.Strokes);
                DialogResult = true;
            };

            var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var colors = new StackPanel { Orientation = Orientation.Horizontal };
            colors.Children.Add(new TextBlock { Text = "Barva: ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            colors.Children.Add(blue); colors.Children.Add(black); colors.Children.Add(clear);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(save); right.Children.Add(cancel);
            DockPanel.SetDock(colors, Dock.Left);
            bar.Children.Add(colors);
            bar.Children.Add(right);

            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock { Text = "Podepište se myší, perem nebo prstem:", Margin = new Thickness(0, 0, 0, 8) });
            root.Children.Add(frame);
            root.Children.Add(bar);
            Content = root;
        }

        private static byte[] Render(StrokeCollection strokes)
        {
            var b = strokes.GetBounds();
            b.Inflate(8, 8);
            const double s = 3; // render at 3x for a crisp result
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(s, s));
                dc.PushTransform(new TranslateTransform(-b.X, -b.Y));
                strokes.Draw(dc);
            }
            var rtb = new RenderTargetBitmap((int)(b.Width * s), (int)(b.Height * s), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            return SignatureStore.EncodePng(rtb);
        }
    }

    /// <summary>Shows a page and lets the user drag and resize the signature on it.</summary>
    public sealed class PlaceSignatureWindow : Window
    {
        private readonly Canvas _canvas = new Canvas();
        private readonly Grid _sig = new Grid { Cursor = Cursors.SizeAll };
        private readonly double _aspect;
        private Point _dragOffset;
        private bool _moving, _resizing;
        private readonly PageItem _item;
        private readonly byte[] _png;
        public Overlay Result { get; private set; }

        public PlaceSignatureWindow(Window owner, PageItem item, byte[] png)
        {
            _item = item;
            _png = png;
            Title = $"Umístit podpis – strana {item.Number}";
            Owner = owner;
            Width = 820; Height = 980;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            Background = new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63));

            var sigBmp = ImageHelper.LoadImage(png, 0);
            _aspect = (double)sigBmp.PixelHeight / Math.Max(1, sigBmp.PixelWidth);
            _sig.Children.Add(new Image { Source = sigBmp, Stretch = Stretch.Fill });
            _sig.Children.Add(new Rectangle { Stroke = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 }, Fill = new SolidColorBrush(Color.FromArgb(0x10, 0x25, 0x63, 0xEB)) });
            var handle = new Border
            {
                Width = 16, Height = 16, Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), BorderBrush = Brushes.White, BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -8, -8), Cursor = Cursors.SizeNWSE
            };
            _sig.Children.Add(handle);

            _sig.MouseLeftButtonDown += (_, e) =>
            {
                _moving = true;
                _dragOffset = e.GetPosition(_sig);
                _sig.CaptureMouse();
                e.Handled = true;
            };
            handle.MouseLeftButtonDown += (_, e) =>
            {
                _resizing = true;
                _sig.CaptureMouse();
                e.Handled = true;
            };
            _sig.MouseMove += (_, e) =>
            {
                var p = e.GetPosition(_canvas);
                if (_moving)
                {
                    double x = Math.Clamp(p.X - _dragOffset.X, 0, Math.Max(0, _canvas.Width - _sig.Width));
                    double y = Math.Clamp(p.Y - _dragOffset.Y, 0, Math.Max(0, _canvas.Height - _sig.Height));
                    Canvas.SetLeft(_sig, x);
                    Canvas.SetTop(_sig, y);
                }
                else if (_resizing)
                {
                    double left = Canvas.GetLeft(_sig), top = Canvas.GetTop(_sig);
                    double w = Math.Max(30, p.X - left);
                    w = Math.Min(w, _canvas.Width - left);
                    if (top + w * _aspect > _canvas.Height) w = (_canvas.Height - top) / _aspect;
                    _sig.Width = w;
                    _sig.Height = w * _aspect;
                }
            };
            _sig.MouseLeftButtonUp += (_, _) => { _moving = _resizing = false; _sig.ReleaseMouseCapture(); };

            var tool = (Style)Application.Current.Resources["ToolButton"];
            var primary = (Style)Application.Current.Resources["PrimaryButton"];
            var ok = new Button { Content = "Vložit podpis", Style = primary, Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
            var cancel = new Button { Content = "Zrušit", Style = tool, Padding = new Thickness(14, 8, 14, 8), IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Foreground = Brushes.White };
            ok.Click += (_, _) =>
            {
                double cw = _canvas.Width, ch = _canvas.Height;
                Result = new Overlay(_png, new Rect(Canvas.GetLeft(_sig) / cw, Canvas.GetTop(_sig) / ch, _sig.Width / cw, _sig.Height / ch), _item.Rotation);
                DialogResult = true;
            };

            var bar = new DockPanel { Margin = new Thickness(14, 10, 14, 10) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ok); buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            bar.Children.Add(new TextBlock { Text = "Podpis přesuňte myší. Velikost změníte tažením za modrý roh.", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(new Viewbox { Child = _canvas, Margin = new Thickness(16, 16, 16, 0), Stretch = Stretch.Uniform });
            Content = root;

            Loaded += async (_, _) =>
            {
                try
                {
                    var raw = (BitmapSource)await Thumbnails.RenderAsync(_item, 1100);
                    BuildPage(raw);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Stránku se nepodařilo zobrazit: " + ex.Message, Title);
                    Close();
                }
            };
        }

        private void BuildPage(BitmapSource raw)
        {
            double w = raw.PixelWidth, h = raw.PixelHeight;
            // page (unrotated) + existing signatures, then rotate to how it looks in the editor
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(raw, new Rect(0, 0, w, h));
                if (_item.Overlays.Count > 0) dc.DrawImage(OverlayRenderer.RenderAt(_item.Overlays, w, h), new Rect(0, 0, w, h));
            }
            var rtb = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            BitmapSource page = _item.Rotation == 0 ? rtb : new TransformedBitmap(rtb, new RotateTransform(_item.Rotation));

            _canvas.Width = page.PixelWidth;
            _canvas.Height = page.PixelHeight;
            _canvas.Children.Add(new Image { Source = page, Width = page.PixelWidth, Height = page.PixelHeight });
            _canvas.Children.Add(_sig);

            _sig.Width = _canvas.Width * 0.3;
            _sig.Height = _sig.Width * _aspect;
            Canvas.SetLeft(_sig, _canvas.Width * 0.62);
            Canvas.SetTop(_sig, Math.Max(0, _canvas.Height * 0.82 - _sig.Height));
        }
    }
}
