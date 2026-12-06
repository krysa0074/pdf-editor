using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinPdf = Windows.Data.Pdf;

namespace PdfEditor
{
    /// <summary>Renders page previews using the PDF engine built into Windows.</summary>
    public static class Thumbnails
    {
        private static readonly Dictionary<SourceFile, WinPdf.PdfDocument> Cache = new();

        private static async Task<WinPdf.PdfDocument> LoadAsync(SourceFile src)
        {
            if (Cache.TryGetValue(src, out var doc)) return doc;
            var stream = new MemoryStream(src.Data).AsRandomAccessStream();
            doc = await WinPdf.PdfDocument.LoadFromStreamAsync(stream);
            Cache[src] = doc;
            return doc;
        }

        public static async Task<int> GetPageCountAsync(SourceFile src) => (int)(await LoadAsync(src)).PageCount;

        public static async Task<ImageSource> RenderPdfPageAsync(SourceFile src, int index, uint width)
        {
            var doc = await LoadAsync(src);
            using var page = doc.GetPage((uint)index);
            using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ras, new WinPdf.PdfPageRenderOptions { DestinationWidth = width });
            var ms = new MemoryStream();
            await ras.AsStream().CopyToAsync(ms);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        public static Task<ImageSource> RenderAsync(PageItem item, uint width) => item.Source.Kind switch
        {
            SourceKind.Pdf => RenderPdfPageAsync(item.Source, item.PageIndex, width),
            SourceKind.Image => Task.Run(() => (ImageSource)ImageHelper.LoadImage(item.Source.Data, (int)width)),
            _ => Task.FromResult(BlankPage((int)width))
        };

        public static ImageSource BlankPage(int width)
        {
            int h = (int)Math.Round(width * PdfBuilder.A4H / PdfBuilder.A4W);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, width, h));
            var rtb = new RenderTargetBitmap(width, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }

    /// <summary>Draws a page's signatures into a transparent bitmap in the unrotated page frame.</summary>
    public static class OverlayRenderer
    {
        public static ImageSource Render(PageItem item)
        {
            if (item.Overlays.Count == 0 || item.Thumbnail is not BitmapSource t) return null;
            return RenderAt(item.Overlays, 600, 600.0 * t.PixelHeight / t.PixelWidth);
        }

        public static BitmapSource RenderAt(IEnumerable<Overlay> overlays, double w, double h)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                foreach (var ov in overlays)
                {
                    var (vw, vh) = PageGeometry.VisualSize(ov.PlacedRotation, w, h);
                    dc.PushTransform(new MatrixTransform(PageGeometry.VisualToRaw(ov.PlacedRotation, w, h)));
                    dc.DrawImage(ImageHelper.LoadImage(ov.Png, 0),
                        new System.Windows.Rect(ov.Bounds.X * vw, ov.Bounds.Y * vh, ov.Bounds.Width * vw, ov.Bounds.Height * vh));
                    dc.Pop();
                }
            }
            var rtb = new RenderTargetBitmap(Math.Max(1, (int)w), Math.Max(1, (int)h), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }

    public static class ImageHelper
    {
        public static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".gif" };

        public static bool IsImage(string path) =>
            Array.IndexOf(Extensions, Path.GetExtension(path).ToLowerInvariant()) >= 0;

        /// <summary>Rotation stored in a photo's EXIF data (phones often use it instead of rotating pixels).</summary>
        public static int GetExifRotation(byte[] data)
        {
            try
            {
                using var ms = new MemoryStream(data);
                var frame = BitmapFrame.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (frame.Metadata is BitmapMetadata md && md.ContainsQuery("System.Photo.Orientation"))
                {
                    var v = Convert.ToInt32(md.GetQuery("System.Photo.Orientation"));
                    return v switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
                }
            }
            catch { /* no metadata */ }
            return 0;
        }

        public static BitmapSource LoadImage(byte[] data, int decodeWidth)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(data);
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            BitmapSource result = bmp;
            int rot = GetExifRotation(data);
            if (rot != 0) result = new TransformedBitmap(bmp, new RotateTransform(rot));
            result.Freeze();
            return result;
        }
    }
}
