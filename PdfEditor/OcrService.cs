using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WinPdf = Windows.Data.Pdf;

namespace PdfEditor
{
    /// <summary>
    /// Text recognition using the OCR engine built into Windows (works offline).
    /// Adds an invisible text layer so the PDF becomes searchable and text can be copied.
    /// </summary>
    public static class OcrService
    {
        public static IReadOnlyList<(string Tag, string Name)> Languages() =>
            OcrEngine.AvailableRecognizerLanguages.Select(l => (l.LanguageTag, l.DisplayName)).ToList();

        public static byte[] AddTextLayer(byte[] pdf, string lang, IProgress<string> progress)
        {
            var engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(lang))
                         ?? throw new InvalidOperationException($"Rozpoznávání textu pro jazyk „{lang}“ není ve Windows nainstalované.");

            var winDoc = WinPdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(pdf).AsRandomAccessStream()).AsTask().GetAwaiter().GetResult();
            var doc = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Modify);
            var font = new XFont("Arial", 10, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
            var invisible = new XSolidBrush(XColor.FromArgb(0, 0, 0, 0));
            double fontHeight = font.GetHeight();
            int n = doc.PageCount;
            int words = 0;

            for (int i = 0; i < n; i++)
            {
                progress?.Report($"Rozpoznávám text: strana {i + 1} z {n}…");
                using var wp = winDoc.GetPage((uint)i);
                double vwDip = wp.Size.Width, vhDip = wp.Size.Height;
                double scale = Math.Min(300 / 96.0, (OcrEngine.MaxImageDimension - 1) / Math.Max(vwDip, vhDip));
                var opts = new WinPdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, vwDip * scale) };

                OcrResult result;
                int pixelWidth;
                using (var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                {
                    wp.RenderToStreamAsync(ras, opts).AsTask().GetAwaiter().GetResult();
                    var dec = BitmapDecoder.CreateAsync(ras).AsTask().GetAwaiter().GetResult();
                    using var sb = dec.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().GetAwaiter().GetResult();
                    pixelWidth = sb.PixelWidth;
                    result = engine.RecognizeAsync(sb).AsTask().GetAwaiter().GetResult();
                }
                if (result.Lines.Count == 0) continue;

                var page = doc.Pages[i];
                int rot = ((page.Rotate % 360) + 360) % 360;
                using (var gfx = PdfBuilder.OpenUnrotated(page, out double w, out double h))
                {
                    var (vw, _) = PageGeometry.VisualSize(rot, w, h);
                    double k = vw / pixelWidth; // pixels -> points
                    gfx.MultiplyTransform(PdfBuilder.ToX(PageGeometry.VisualToRaw(rot, w, h)));
                    foreach (var line in result.Lines)
                    {
                        foreach (var word in line.Words)
                        {
                            var r = word.BoundingRect;
                            if (r.Width <= 0 || r.Height <= 0 || string.IsNullOrWhiteSpace(word.Text)) continue;
                            var text = word.Text + " ";
                            var size = gfx.MeasureString(text, font);
                            if (size.Width <= 0) continue;
                            var st = gfx.Save();
                            gfx.TranslateTransform(r.X * k, r.Y * k);
                            // stretch the invisible word over the box the recognizer found
                            gfx.ScaleTransform(r.Width * k / gfx.MeasureString(word.Text, font).Width, r.Height * k / fontHeight);
                            gfx.DrawString(text, font, invisible, 0, 0, XStringFormats.TopLeft);
                            gfx.Restore(st);
                            words++;
                        }
                    }
                }
                MakeTextInvisible(page);
                page.Rotate = rot;
            }

            progress?.Report("Ukládám…");
            using var outMs = new MemoryStream();
            doc.Save(outMs, false);
            LastWordCount = words;
            return outMs.ToArray();
        }

        /// <summary>
        /// Switches the text we just appended to PDF render mode 3 ("invisible"): it is not drawn,
        /// but viewers still use it for search, selection and copy.
        /// </summary>
        private static void MakeTextInvisible(PdfPage page)
        {
            var elems = page.Contents.Elements;
            if (elems.Count == 0) return;
            var item = elems[elems.Count - 1];
            if ((item is PdfSharp.Pdf.Advanced.PdfReference r ? r.Value : item) is not PdfDictionary dict || dict.Stream == null) return;
            bool filtered = dict.Elements.ContainsKey("/Filter");
            var raw = filtered ? dict.Stream.UnfilteredValue : dict.Stream.Value;
            var s = System.Text.Encoding.Latin1.GetString(raw);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![A-Za-z])BT(?![A-Za-z])", "BT 3 Tr");
            if (filtered) { dict.Elements.Remove("/Filter"); dict.Elements.Remove("/DecodeParms"); }
            dict.Stream.Value = System.Text.Encoding.Latin1.GetBytes(s);
        }

        /// <summary>Number of words recognized by the last run (for the status message).</summary>
        public static volatile int LastWordCount;
    }
}
