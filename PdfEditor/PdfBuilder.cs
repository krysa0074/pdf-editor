using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PdfEditor
{
    public sealed record BuildResult(long Size, int ImagesCompressed);

    /// <summary>Builds the output PDF from the page list.</summary>
    public static class PdfBuilder
    {
        public const double A4W = 595.28, A4H = 841.89;
        public const int MaxDpi = 110, MaxQuality = 50;

        public sealed record PageSpec(SourceFile Source, int PageIndex, int Rotation, IReadOnlyList<Overlay> Overlays = null);

        public static PageSpec Spec(PageItem p) =>
            new PageSpec(p.Source, p.PageIndex, p.Rotation, p.Overlays.ToArray());

        private static int Norm(int r) => ((r % 360) + 360) % 360;

        public static byte[] BuildBytes(IList<PageSpec> pages, BuildOptions o, IProgress<string> progress, out int imagesCompressed)
        {
            var output = new PdfDocument();
            var opened = new Dictionary<SourceFile, PdfDocument>();

            for (int i = 0; i < pages.Count; i++)
            {
                var p = pages[i];
                PdfPage page;
                int baseRot = 0;
                switch (p.Source.Kind)
                {
                    case SourceKind.Pdf:
                        if (!opened.TryGetValue(p.Source, out var src))
                        {
                            try { src = PdfReader.Open(new MemoryStream(p.Source.Data), PdfDocumentOpenMode.Import); }
                            catch (Exception ex)
                            {
                                throw new InvalidOperationException($"Soubor „{p.Source.Name}“ nelze načíst: {ex.Message}", ex);
                            }
                            opened[p.Source] = src;
                        }
                        page = output.AddPage(src.Pages[p.PageIndex]);
                        baseRot = Norm(page.Rotate);
                        break;
                    case SourceKind.Image:
                        page = AddImagePage(output, p.Source.Data, o.ImageMode);
                        break;
                    default:
                        page = output.AddPage();
                        page.MediaBox = new PdfRectangle(new XPoint(0, 0), new XPoint(A4W, A4H));
                        break;
                }

                int finalRot = Norm(baseRot + p.Rotation);
                bool hasOverlays = p.Overlays != null && p.Overlays.Count > 0;
                if (hasOverlays || o.PageNumbers)
                    DrawOnPage(page, baseRot, finalRot, p.Overlays, o.PageNumbers ? i + 1 : 0);
                page.Rotate = finalRot;
            }

            bool raster = o.Compression == CompressionLevel.Max;
            imagesCompressed = o.Compression == CompressionLevel.None || raster ? 0 : Compressor.Compress(output, o.Compression);
            output.Options.CompressContentStreams = true;
            output.Options.NoCompression = false;
            output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                output.Save(ms, false);
                bytes = ms.ToArray();
            }

            if (raster)
            {
                bytes = Compressor.Rasterize(bytes, MaxDpi, MaxQuality, progress);
                imagesCompressed = pages.Count;
            }

            if (!string.IsNullOrEmpty(o.OcrLanguage))
                bytes = OcrService.AddTextLayer(bytes, o.OcrLanguage, progress);
            return bytes;
        }

        public static BuildResult Build(IList<PageSpec> pages, string outPath, BuildOptions o, IProgress<string> progress = null)
        {
            var bytes = BuildBytes(pages, o, progress, out int compressed);
            WriteAtomic(outPath, bytes);
            return new BuildResult(bytes.Length, compressed);
        }

        /// <summary>Write to a temp file first so a failure never destroys an existing file.</summary>
        public static void WriteAtomic(string path, byte[] bytes)
        {
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }

        /// <summary>
        /// Opens drawing on a page in its unrotated frame (Rotate temporarily 0) and returns
        /// the page size W x H. Caller sets the final Rotate afterwards.
        /// </summary>
        public static XGraphics OpenUnrotated(PdfPage page, out double w, out double h)
        {
            page.Rotate = 0;
            page.Orientation = PdfSharp.PageOrientation.Portrait;
            var mb = page.MediaBox;
            w = Math.Abs(mb.Width);
            h = Math.Abs(mb.Height);
            return XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        }

        public static XMatrix ToX(System.Windows.Media.Matrix m) => new XMatrix(m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY);

        private static void DrawOnPage(PdfPage page, int baseRot, int finalRot, IReadOnlyList<Overlay> overlays, int number)
        {
            using var gfx = OpenUnrotated(page, out double w, out double h);
            if (overlays != null)
            {
                foreach (var ov in overlays)
                {
                    int rot = Norm(baseRot + ov.PlacedRotation);
                    var (vw, vh) = PageGeometry.VisualSize(rot, w, h);
                    var st = gfx.Save();
                    gfx.MultiplyTransform(ToX(PageGeometry.VisualToRaw(rot, w, h)));
                    var img = XImage.FromStream(new MemoryStream(ov.Png));
                    var b = ov.Bounds;
                    gfx.DrawImage(img, b.X * vw, b.Y * vh, b.Width * vw, b.Height * vh);
                    gfx.Restore(st);
                }
            }
            if (number > 0)
            {
                var (vw, vh) = PageGeometry.VisualSize(finalRot, w, h);
                var st = gfx.Save();
                gfx.MultiplyTransform(ToX(PageGeometry.VisualToRaw(finalRot, w, h)));
                var font = new XFont("Arial", 10);
                gfx.DrawString(number.ToString(), font, new XSolidBrush(XColor.FromArgb(255, 80, 80, 80)),
                    new XRect(0, vh - 32, vw, 16), XStringFormats.Center);
                gfx.Restore(st);
            }
        }

        private static PdfPage AddImagePage(PdfDocument doc, byte[] data, ImagePageMode mode)
        {
            var img = XImage.FromStream(new MemoryStream(data));
            int exif = ImageHelper.GetExifRotation(data);
            bool swap = exif == 90 || exif == 270;
            double iw = swap ? img.PixelHeight : img.PixelWidth;
            double ih = swap ? img.PixelWidth : img.PixelHeight;

            double pw, ph;
            if (mode == ImagePageMode.A4)
            {
                bool landscape = iw > ih;
                pw = landscape ? A4H : A4W;
                ph = landscape ? A4W : A4H;
            }
            else
            {
                double s0 = A4H / Math.Max(iw, ih);
                pw = iw * s0;
                ph = ih * s0;
            }

            var page = doc.AddPage();
            page.MediaBox = new PdfRectangle(new XPoint(0, 0), new XPoint(pw, ph));

            double s = Math.Min(pw / iw, ph / ih);
            double dw = iw * s, dh = ih * s;
            using (var gfx = XGraphics.FromPdfPage(page))
            {
                gfx.TranslateTransform(pw / 2, ph / 2);
                if (exif != 0) gfx.RotateTransform(exif);
                double w = swap ? dh : dw, h = swap ? dw : dh;
                gfx.DrawImage(img, -w / 2, -h / 2, w, h);
            }
            return page;
        }

        /// <summary>All pages of a PDF file on disk, unchanged.</summary>
        public static List<PageSpec> SpecsForFile(string path)
        {
            var src = SourceFile.Load(path);
            PdfDocument probe;
            try { probe = PdfReader.Open(new MemoryStream(src.Data), PdfDocumentOpenMode.Import); }
            catch (Exception ex) { throw new InvalidOperationException($"Soubor „{src.Name}“ nelze načíst: {ex.Message}", ex); }
            var specs = new List<PageSpec>();
            for (int i = 0; i < probe.PageCount; i++) specs.Add(new PageSpec(src, i, 0));
            return specs;
        }

        /// <summary>WPF imaging is happiest on an STA thread, so heavy work runs on one.</summary>
        public static Task<T> RunSta<T>(Func<T> work)
        {
            var tcs = new TaskCompletionSource<T>();
            var t = new Thread(() =>
            {
                try { tcs.SetResult(work()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            return tcs.Task;
        }
    }
}
