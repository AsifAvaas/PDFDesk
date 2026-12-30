using PDFDesk.Core.Models;

namespace PDFDesk.Core.Interfaces;

/// <summary>
/// Supported image export formats for rasterized PDF pages.
/// </summary>
public enum PageImageExportFormat
{
    Png,
    Jpeg
}

/// <summary>
/// Describes how a page in a modified document maps to either an original source page or a newly inserted blank page,
/// along with any annotations/content to persist onto that page.
/// </summary>
public sealed record PagePlanEntry(
    int? SourcePageIndex,
    PageRotation AddedRotation = PageRotation.Rotate0,
    double BlankWidthPoints = 612,
    double BlankHeightPoints = 792,
    IReadOnlyList<PdfAnnotation>? Annotations = null,
    IReadOnlyList<PdfFormField>? FormFields = null,
    bool FlattenForms = false);

/// <summary>
/// Abstraction for lossless structural and annotation-level PDF editing.
/// </summary>
public interface IPdfEditor
{
    /// <summary>
    /// Gets whether the external <c>qpdf</c> CLI binary is available on this system.
    /// When unavailable, the built-in PDFium structural engine is used seamlessly.
    /// </summary>
    bool IsQpdfAvailable { get; }

    /// <summary>
    /// Saves a modified document according to <paramref name="pagePlan"/> (reordered, rotated, deleted, blank pages,
    /// annotations, inserted content, and optional headers/footers/watermarks) to <paramref name="outputPath"/> with zero watermarks.
    /// </summary>
    Task SaveWithPagePlanAsync(
        string sourcePath,
        IReadOnlyList<PagePlanEntry> pagePlan,
        string outputPath,
        string? password = null,
        DocumentOverlayOptions? overlayOptions = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Merges multiple PDF files in order into a single output PDF file.
    /// </summary>
    Task MergeAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts the specified 0-based page indices from <paramref name="inputPath"/> into a new PDF file.
    /// </summary>
    Task SplitAsync(
        string inputPath,
        IReadOnlyList<int> pageIndices,
        string outputPath,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Abstraction for offline OCR text recognition on scanned PDF pages (implemented in Phase 7).
/// </summary>
public interface IOcrEngine
{
    bool IsAvailable { get; }
    Task<string> RecognizePageAsync(RenderedPageBitmap pageImage, string language = "eng", CancellationToken cancellationToken = default);
}
