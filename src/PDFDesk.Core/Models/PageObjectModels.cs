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
/// Describes an existing native object inside a PDF page (text run, image, or vector path).
/// </summary>
public sealed record PdfPageObjectInfo(
    int ObjectIndex,
    PdfPageObjectType ObjectType,
    Rect2D PdfBounds,
    string Text = "",
    double FontSize = 12.0);

/// <summary>
/// A logical multi-line editable text block reconstructed from fragmented PDF text runs
/// by <see cref="TextBlockClusterer"/>.
/// </summary>
public sealed record PdfTextBlock(
    IReadOnlyList<int> ObjectIndices,
    Rect2D PdfBounds,
    string Text,
    double FontSize);

/// <summary>
/// Represents an in-place edit applied to one or more existing PDF page objects (move, resize, rotate,
/// delete, or replace text with automatic font fallback).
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
    public double FontSize { get; set; } = 12.0;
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
