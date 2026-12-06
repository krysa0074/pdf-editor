using System;
using System.IO;
using WinPdf = Windows.Data.Pdf;

namespace PdfEditor
{
    /// <summary>Saves PDF pages as image files.</summary>
    public static class Exporter
    {
        public static int ExportImages(byte[] pdf, string folder, string baseName, bool png, int dpi, IProgress<string> progress)
        {
            var doc = WinPdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(pdf).AsRandomAccessStream()).AsTask().GetAwaiter().GetResult();
            int n = (int)doc.PageCount;
            string ext = png ? "png" : "jpg";
            for (int i = 0; i < n; i++)
            {
                progress?.Report($"Ukládám obrázek {i + 1} z {n}…");
                using var page = doc.GetPage((uint)i);
                var opts = new WinPdf.PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, page.Size.Width / 96.0 * dpi),
                    BitmapEncoderId = png ? Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId
                                          : Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId
                };
                using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                page.RenderToStreamAsync(ras, opts).AsTask().GetAwaiter().GetResult();
                var name = n == 1 ? $"{baseName}.{ext}" : $"{baseName}_{i + 1:D3}.{ext}";
                using var fs = File.Create(Path.Combine(folder, name));
                ras.AsStream().CopyTo(fs);
            }
            return n;
        }
    }
}
