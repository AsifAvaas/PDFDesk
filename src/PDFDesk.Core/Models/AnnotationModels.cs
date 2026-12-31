using PDFDesk.Core.Services;

namespace PDFDesk.Core.Models;

/// <summary>
/// Active interactive tool on the annotation canvas.
/// </summary>
public enum AnnotationTool
{
    Select,
    Highlight,
    Underline,
    Strikethrough,
    Ink,
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    StickyNote,
    TextBox,
    Image,
    Stamp,
    Redaction,
    Eraser
}

/// <summary>
/// Platform-agnostic RGBA color value for annotations and content insertion.
/// </summary>
public readonly record struct PdfColor(byte R, byte G, byte B, byte A = 255)
{
    public static PdfColor Yellow => new(250, 204, 21, 255);
    public static PdfColor Red => new(239, 68, 68, 255);
    public static PdfColor Blue => new(59, 130, 246, 255);
    public static PdfColor Green => new(34, 197, 94, 255);
    public static PdfColor Black => new(17, 24, 39, 255);
    public static PdfColor Orange => new(249, 115, 22, 255);
    public static PdfColor Purple => new(168, 85, 247, 255);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>
/// Represents an annotation or inserted content item anchored in PDF page coordinates (72 DPI points, bottom-left origin).
/// </summary>
public sealed class PdfAnnotation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public AnnotationTool Type { get; init; }
    public Rect2D PdfBounds { get; set; }
    public List<Point2D> PdfPoints { get; init; } = [];
    public List<Rect2D> PdfQuadRects { get; init; } = [];
    public PdfColor Color { get; set; } = PdfColor.Yellow;
    public double StrokeWidth { get; set; } = 2.0;
    public double Opacity { get; set; } = 1.0;
    public string Text { get; set; } = string.Empty;
    public double FontSize { get; set; } = 14.0;
    public bool IsBold { get; set; }
    public bool IsItalic { get; set; }
    public bool IsUnderline { get; set; }
    public byte[]? ImageBgraPixels { get; set; }
    public int ImagePixelWidth { get; set; }
    public int ImagePixelHeight { get; set; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public PdfAnnotation Clone() => new()
    {
        Id = Id,
        Type = Type,
        PdfBounds = PdfBounds,
        PdfPoints = [.. PdfPoints],
        PdfQuadRects = [.. PdfQuadRects],
        Color = Color,
        StrokeWidth = StrokeWidth,
        Opacity = Opacity,
        Text = Text,
        FontSize = FontSize,
        IsBold = IsBold,
        IsItalic = IsItalic,
        IsUnderline = IsUnderline,
        ImageBgraPixels = ImageBgraPixels,
        ImagePixelWidth = ImagePixelWidth,
        ImagePixelHeight = ImagePixelHeight,
        CreatedAtUtc = CreatedAtUtc
    };
}

/// <summary>
/// Represents a contiguous text selection on a PDF page with its extracted text and per-line PDF bounding boxes.
/// </summary>
public sealed record PdfTextSelection(
    int PageIndex,
    string Text,
    IReadOnlyList<Rect2D> PdfRects);

/// <summary>
/// Optional document-wide header, footer, page numbers, and watermark settings applied when saving.
/// </summary>
public sealed record DocumentOverlayOptions(
    string? HeaderText = null,
    string? FooterText = null,
    bool IncludePageNumbers = false,
    string? WatermarkText = null,
    double WatermarkOpacity = 0.22,
    double WatermarkFontSize = 48.0)
{
    public bool HasAnyOverlay =>
        !string.IsNullOrWhiteSpace(HeaderText) ||
        !string.IsNullOrWhiteSpace(FooterText) ||
        IncludePageNumbers ||
        !string.IsNullOrWhiteSpace(WatermarkText);
}
