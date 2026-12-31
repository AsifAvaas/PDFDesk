using PDFDesk.Core.Services;

namespace PDFDesk.Core.Models;

/// <summary>
/// PDFium native page object types.
/// </summary>
public enum PdfPageObjectType
{
    Unknown = 0,
    Text = 1,
    Path = 2,
    Image = 3,
    Shading = 4,
    Form = 5
}

/// <summary>
/// Paragraph horizontal text alignment (MS Word style).
/// </summary>
public enum PdfTextAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
    Justify = 3
}

/// <summary>
/// A styled text run inside a rich-text PDF paragraph, preserving per-word Bold, Italic, Underline, and Color.
/// </summary>
public sealed record TextRunSpan(
    string Text,
    bool IsBold = false,
    bool IsItalic = false,
    bool IsUnderline = false,
    PdfColor? Color = null);

/// <summary>
/// Describes an existing native object inside a PDF page (text run, image, or vector path),
/// including exact typography (font family, size, weight, italic, and fill color) for text runs.
/// </summary>
public sealed record PdfPageObjectInfo(
    int ObjectIndex,
    PdfPageObjectType ObjectType,
    Rect2D PdfBounds,
    string Text = "",
    double FontSize = 12.0,
    string FontFamily = "Helvetica",
    bool IsBold = false,
    bool IsItalic = false,
    PdfColor? FillColor = null);

/// <summary>
/// A logical multi-line editable text block reconstructed from fragmented PDF text runs
/// by <see cref="TextBlockClusterer"/>, preserving exact per-word rich-text spans and line spacing.
/// </summary>
public sealed record PdfTextBlock(
    IReadOnlyList<int> ObjectIndices,
    Rect2D PdfBounds,
    string Text,
    double FontSize,
    string FontFamily = "Helvetica",
    bool IsBold = false,
    bool IsItalic = false,
    PdfColor? TextColor = null,
    double LineHeight = 0,
    IReadOnlyList<TextRunSpan>? Spans = null,
    bool IsUnderline = false);

/// <summary>
/// Represents an in-place edit applied to one or more existing PDF page objects (move, resize, rotate,
/// delete, or replace text preserving exact font family, size, color, style, and baseline).
/// </summary>
public sealed class PageObjectEdit
{
    public IReadOnlyList<int> ObjectIndices { get; init; } = [];
    public PdfPageObjectType ObjectType { get; init; }
    public Rect2D OriginalPdfBounds { get; init; }
    public bool IsDeleted { get; set; }
    public double DeltaX { get; set; }
    public double DeltaY { get; set; }
    public double ScaleX { get; set; } = 1.0;
    public double ScaleY { get; set; } = 1.0;
    public double RotationDegrees { get; set; }
    public string? ReplacementText { get; set; }
    public IReadOnlyList<TextRunSpan>? RichSpans { get; set; }
    public string FontFamily { get; set; } = "Helvetica";
    public double FontSize { get; set; } = 12.0;
    public double LineHeight { get; set; }
    public PdfColor TextColor { get; set; } = PdfColor.Black;
    public bool IsBold { get; set; }
    public bool IsItalic { get; set; }
    public bool IsUnderline { get; set; }
    public PdfTextAlignment Alignment { get; set; } = PdfTextAlignment.Left;
    public bool MaskOriginalBackground { get; set; }
}

/// <summary>
/// A single word recognized by Tesseract OCR with its image pixel bounding box and confidence (0..100).
/// </summary>
public sealed record OcrWordBox(
    string Text,
    Rect2D PixelBounds,
    double Confidence);

/// <summary>
/// Full OCR output for a single rendered PDF page.
/// </summary>
public sealed record OcrPageResult(
    string FullText,
    IReadOnlyList<OcrWordBox> Words,
    int ImageWidth,
    int ImageHeight);
