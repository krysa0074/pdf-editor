using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace PdfEditor
{
    public enum SourceKind { Pdf, Image, Blank }

    /// <summary>A file loaded into memory (so the file on disk can be overwritten safely).</summary>
    public sealed class SourceFile
    {
        public string Path { get; init; }
        public string Name => Kind == SourceKind.Blank ? "Prázdná stránka" : System.IO.Path.GetFileName(Path);
        public byte[] Data { get; init; }
        public SourceKind Kind { get; init; }
        public bool IsPdf => Kind == SourceKind.Pdf;
        public bool IsImage => Kind == SourceKind.Image;
        public bool IsBlank => Kind == SourceKind.Blank;

        public static readonly SourceFile Blank = new SourceFile { Kind = SourceKind.Blank, Path = "", Data = System.Array.Empty<byte>() };

        public static SourceFile Load(string path) => new SourceFile
        {
            Path = path,
            Data = File.ReadAllBytes(path),
            Kind = System.IO.Path.GetExtension(path).Equals(".pdf", System.StringComparison.OrdinalIgnoreCase)
                ? SourceKind.Pdf : SourceKind.Image
        };
    }

    /// <summary>
    /// An image (signature) placed on a page. Bounds are normalized (0..1) in the page as it
    /// looked on screen when placed, i.e. with the page rotated by <see cref="PlacedRotation"/>.
    /// </summary>
    public sealed record Overlay(byte[] Png, Rect Bounds, int PlacedRotation);

    public sealed class PageItem : INotifyPropertyChanged
    {
        public PageItem(SourceFile source, int pageIndex)
        {
            Source = source;
            PageIndex = pageIndex;
        }

        public SourceFile Source { get; }
        public int PageIndex { get; }
        public bool IsPdf => Source.IsPdf;

        public string Caption => IsPdf ? $"{Source.Name} · str. {PageIndex + 1}" : Source.Name;

        private int _rotation;
        public int Rotation { get => _rotation; set { _rotation = ((value % 360) + 360) % 360; OnChanged(); } }

        private ImageSource _thumbnail;
        public ImageSource Thumbnail { get => _thumbnail; set { _thumbnail = value; OnChanged(); } }

        private ImageSource _overlayImage;
        /// <summary>Overlays drawn in the unrotated page frame, stacked over the thumbnail.</summary>
        public ImageSource OverlayImage { get => _overlayImage; set { _overlayImage = value; OnChanged(); } }

        private List<Overlay> _overlays = new();
        public List<Overlay> Overlays
        {
            get => _overlays;
            set { _overlays = value ?? new(); OverlayImage = OverlayRenderer.Render(this); OnChanged(); OnChanged(nameof(HasOverlays)); }
        }
        public bool HasOverlays => _overlays.Count > 0;

        private int _number;
        public int Number { get => _number; set { _number = value; OnChanged(); } }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnChanged([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Max = every page is turned into a JPEG image (smallest, text no longer selectable).</summary>
    public enum CompressionLevel { None, Low, Medium, High, Max }
    public enum ImagePageMode { A4, FitImage }

    public sealed record BuildOptions(
        CompressionLevel Compression = CompressionLevel.None,
        ImagePageMode ImageMode = ImagePageMode.A4,
        bool PageNumbers = false,
        string OcrLanguage = null);

    /// <summary>Maps coordinates between the on-screen (rotated) page and the unrotated page.</summary>
    public static class PageGeometry
    {
        /// <summary>
        /// Matrix that maps a point in the visual frame (page rotated clockwise by <paramref name="rot"/>,
        /// top-left origin, y down) to the unrotated frame of size W x H.
        /// </summary>
        public static Matrix VisualToRaw(int rot, double w, double h) => (((rot % 360) + 360) % 360) switch
        {
            90 => new Matrix(0, -1, 1, 0, 0, h),
            180 => new Matrix(-1, 0, 0, -1, w, h),
            270 => new Matrix(0, 1, -1, 0, w, 0),
            _ => Matrix.Identity
        };

        public static (double w, double h) VisualSize(int rot, double w, double h) =>
            rot % 180 == 0 ? (w, h) : (h, w);
    }
}
