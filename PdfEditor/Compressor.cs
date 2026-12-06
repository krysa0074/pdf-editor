using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace PdfEditor
{
    /// <summary>
    /// Shrinks a PDF by re-encoding embedded images as JPEG at a lower resolution/quality.
    /// Text and vector graphics are left untouched, so they stay sharp.
    /// </summary>
    public static class Compressor
    {
        private static (int dpi, int quality, bool touchLossless) Params(CompressionLevel l) => l switch
        {
            CompressionLevel.Low => (200, 80, false),
            CompressionLevel.Medium => (150, 65, true),
            _ => (100, 45, true),
        };

        /// <summary>
        /// Strongest mode: renders every page to a JPEG and builds a new PDF from those images.
        /// Works for any PDF (fonts, vector art, print-CMYK images…), but text becomes part of the picture.
        /// </summary>
        public static byte[] Rasterize(byte[] pdf, int dpi, int quality, IProgress<string> progress)
        {
            var win = Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(pdf).AsRandomAccessStream()).AsTask().GetAwaiter().GetResult();
            var outDoc = new PdfDocument();
            int n = (int)win.PageCount;
            for (int i = 0; i < n; i++)
            {
                progress?.Report($"Převádím stránku {i + 1} z {n}…");
                using var page = win.GetPage((uint)i);
                double wDip = page.Size.Width, hDip = page.Size.Height;
                byte[] jpeg;
                using (var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                {
                    var opts = new Windows.Data.Pdf.PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, wDip / 96.0 * dpi),
                        BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.BmpEncoderId
                    };
                    page.RenderToStreamAsync(ras, opts).AsTask().GetAwaiter().GetResult();
                    var ms = new MemoryStream();
                    ras.AsStream().CopyTo(ms);
                    ms.Position = 0;
                    var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    var enc = new JpegBitmapEncoder { QualityLevel = quality };
                    enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0)));
                    using var outMs = new MemoryStream();
                    enc.Save(outMs);
                    jpeg = outMs.ToArray();
                }
                var p = outDoc.AddPage();
                double wPt = wDip * 72 / 96, hPt = hDip * 72 / 96;
                p.MediaBox = new PdfRectangle(new PdfSharp.Drawing.XPoint(0, 0), new PdfSharp.Drawing.XPoint(wPt, hPt));
                using var gfx = PdfSharp.Drawing.XGraphics.FromPdfPage(p);
                gfx.DrawImage(PdfSharp.Drawing.XImage.FromStream(new MemoryStream(jpeg)), 0, 0, wPt, hPt);
            }
            outDoc.Options.CompressContentStreams = true;
            using var result = new MemoryStream();
            outDoc.Save(result, false);
            return result.ToArray();
        }

        public static int Compress(PdfDocument doc, CompressionLevel level)
        {
            var (dpi, quality, lossless) = Params(level);
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            int count = 0;
            foreach (PdfPage page in doc.Pages)
            {
                var mb = page.MediaBox;
                double longPt = Math.Max(Math.Abs(mb.Width), Math.Abs(mb.Height));
                int maxPx = Math.Max(300, (int)(longPt / 72.0 * dpi));
                count += ProcessResources(page.Elements.GetDictionary("/Resources"), maxPx, quality, lossless, seen, 0);
            }
            return count;
        }

        private static PdfItem Deref(PdfItem item) => item is PdfReference r ? r.Value : item;

        private static int ProcessResources(PdfDictionary res, int maxPx, int q, bool lossless, HashSet<object> seen, int depth)
        {
            if (res == null || depth > 12) return 0;
            var xobjs = res.Elements.GetDictionary("/XObject");
            if (xobjs == null) return 0;
            int n = 0;
            foreach (var key in new List<string>(xobjs.Elements.Keys))
            {
                if (Deref(xobjs.Elements[key]) is not PdfDictionary x || !seen.Add(x)) continue;
                var sub = x.Elements.GetName("/Subtype");
                if (sub == "/Image")
                {
                    try { if (TryRecompress(x, maxPx, q, lossless)) n++; }
                    catch { /* leave the image as it is */ }
                }
                else if (sub == "/Form")
                {
                    n += ProcessResources(x.Elements.GetDictionary("/Resources"), maxPx, q, lossless, seen, depth + 1);
                }
            }
            return n;
        }

        private static int Components(PdfItem cs)
        {
            cs = Deref(cs);
            if (cs is PdfName n)
                return n.Value switch { "/DeviceRGB" => 3, "/DeviceGray" => 1, _ => 0 };
            if (cs is PdfArray a && a.Elements.Count >= 1 && Deref(a.Elements[0]) is PdfName first)
            {
                switch (first.Value)
                {
                    case "/ICCBased":
                        if (a.Elements.Count >= 2 && Deref(a.Elements[1]) is PdfDictionary d)
                        {
                            int c = d.Elements.GetInteger("/N");
                            return c == 1 || c == 3 ? c : 0;
                        }
                        return 0;
                    case "/CalRGB": return 3;
                    case "/CalGray": return 1;
                }
            }
            return 0;
        }

        private static List<string> Filters(PdfDictionary d)
        {
            var list = new List<string>();
            var f = Deref(d.Elements["/Filter"]);
            if (f is PdfName n) list.Add(n.Value);
            else if (f is PdfArray a)
                foreach (var it in a.Elements)
                    if (Deref(it) is PdfName nn) list.Add(nn.Value);
            return list;
        }

        private static PdfDictionary DecodeParms(PdfDictionary d)
        {
            var p = Deref(d.Elements["/DecodeParms"]);
            if (p is PdfDictionary pd) return pd;
            if (p is PdfArray a && a.Elements.Count > 0) return Deref(a.Elements[0]) as PdfDictionary;
            return null;
        }

        private static bool TryRecompress(PdfDictionary img, int maxPx, int quality, bool lossless)
        {
            if (img.Stream == null) return false;
            if (img.Elements.GetBoolean("/ImageMask")) return false;
            if (img.Elements.ContainsKey("/Decode") || img.Elements.ContainsKey("/Mask")) return false;

            int w = img.Elements.GetInteger("/Width");
            int h = img.Elements.GetInteger("/Height");
            int bpc = img.Elements.GetInteger("/BitsPerComponent");
            int comps = Components(img.Elements["/ColorSpace"]);
            if (comps == 0 || w < 64 || h < 64) return false;

            byte[] raw = img.Stream.Value;
            if (raw == null || raw.Length < 4096) return false;
            var filters = Filters(img);

            BitmapSource src;
            if (filters.Count == 1 && filters[0] == "/DCTDecode")
            {
                var dec = new JpegBitmapDecoder(new MemoryStream(raw),
                    BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.OnLoad);
                src = dec.Frames[0];
                if (src.Format == PixelFormats.Cmyk32) return false;
            }
            else if (lossless && bpc == 8 && (filters.Count == 0 || (filters.Count == 1 && filters[0] == "/FlateDecode")))
            {
                byte[] pixels = filters.Count == 0 ? raw : Inflate(raw);
                var parms = DecodeParms(img);
                int predictor = parms?.Elements.GetInteger("/Predictor") ?? 1;
                if (predictor >= 10) pixels = UnPng(pixels, comps, w);
                else if (predictor > 1) return false;

                int stride = w * comps;
                if (pixels.Length < stride * h) return false;
                src = BitmapSource.Create(w, h, 96, 96, comps == 1 ? PixelFormats.Gray8 : PixelFormats.Rgb24, null, pixels, stride);
            }
            else return false;

            double scale = Math.Min(1.0, (double)maxPx / Math.Max(src.PixelWidth, src.PixelHeight));
            if (scale < 0.98)
            {
                var tb = new TransformedBitmap(src, new ScaleTransform(scale, scale));
                RenderOptions.SetBitmapScalingMode(tb, BitmapScalingMode.HighQuality);
                src = tb;
            }
            src = new FormatConvertedBitmap(src, comps == 1 ? PixelFormats.Gray8 : PixelFormats.Bgr24, null, 0);

            var enc = new JpegBitmapEncoder { QualityLevel = quality };
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var bytes = ms.ToArray();

            if (bytes.Length >= raw.Length * 0.9) return false; // not worth it

            img.Stream.Value = bytes;
            img.Elements.SetName("/Filter", "/DCTDecode");
            img.Elements.Remove("/DecodeParms");
            img.Elements.SetInteger("/Width", src.PixelWidth);
            img.Elements.SetInteger("/Height", src.PixelHeight);
            img.Elements.SetInteger("/BitsPerComponent", 8);
            img.Elements.SetInteger("/Length", bytes.Length);
            return true;
        }

        private static byte[] Inflate(byte[] data)
        {
            using var input = new MemoryStream(data);
            using var z = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            z.CopyTo(output);
            return output.ToArray();
        }

        /// <summary>Undo PNG row predictors (8 bits per component).</summary>
        private static byte[] UnPng(byte[] data, int comps, int columns)
        {
            int bpp = comps;
            int rowLen = columns * comps;
            int rows = data.Length / (rowLen + 1);
            var outp = new byte[rows * rowLen];
            for (int r = 0; r < rows; r++)
            {
                int ft = data[r * (rowLen + 1)];
                int inOff = r * (rowLen + 1) + 1;
                int o = r * rowLen;
                int prev = o - rowLen;
                for (int i = 0; i < rowLen; i++)
                {
                    int x = data[inOff + i];
                    int a = i >= bpp ? outp[o + i - bpp] : 0;
                    int b = r > 0 ? outp[prev + i] : 0;
                    int c = (r > 0 && i >= bpp) ? outp[prev + i - bpp] : 0;
                    int v = ft switch
                    {
                        1 => x + a,
                        2 => x + b,
                        3 => x + ((a + b) >> 1),
                        4 => x + Paeth(a, b, c),
                        _ => x
                    };
                    outp[o + i] = (byte)v;
                }
            }
            return outp;
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
