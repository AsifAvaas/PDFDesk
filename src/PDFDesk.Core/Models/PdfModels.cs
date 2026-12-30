namespace PDFDesk.Core.Models;

/// <summary>
/// Clockwise page rotation in 90-degree increments.
/// </summary>
public enum PageRotation
{
    Rotate0 = 0,
    Rotate90 = 90,
    Rotate180 = 180,
    Rotate270 = 270
}

/// <summary>
/// Represents the dimensions of a PDF page in PDF points (72 points per inch).
/// </summary>
public readonly record struct PdfPageSize(double WidthPoints, double HeightPoints, PageRotation Rotation = PageRotation.Rotate0);

/// <summary>
/// High-level metadata describing an opened PDF document.
/// </summary>
public sealed record PdfDocumentInfo(
    string FilePath,
    string FileName,
    int PageCount,
    string? Title = null,
    string? Author = null);

/// <summary>
/// Platform-agnostic BGRA8888 pixel buffer returned by <see cref="Interfaces.IPdfRenderer"/>.
/// </summary>
public sealed record RenderedPageBitmap(
    int Width,
    int Height,
    int Stride,
    byte[] BgraPixels);
