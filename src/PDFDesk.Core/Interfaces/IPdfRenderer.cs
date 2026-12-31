using PDFDesk.Core.Models;

namespace PDFDesk.Core.Interfaces;

/// <summary>
/// Abstraction for loading, rendering, inspecting, and searching PDF documents without UI dependencies.
/// </summary>
public interface IPdfRenderer : IDisposable
{
    /// <summary>
    /// Gets whether the underlying rendering engine is initialized and available.
    /// </summary>
    bool IsEngineAvailable { get; }

    /// <summary>
    /// Opens a PDF document from disk and returns its metadata.
    /// </summary>
    Task<PdfDocumentInfo> OpenDocumentAsync(string filePath, string? password = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the dimensions of the specified 0-based page index in PDF points.
    /// </summary>
    PdfPageSize GetPageSize(int pageIndex);

    /// <summary>
    /// Renders the specified 0-based page index to a BGRA8888 pixel buffer.
    /// </summary>
    Task<RenderedPageBitmap> RenderPageAsync(
        int pageIndex,
        int pixelWidth,
        int pixelHeight,
        PageRotation rotation = PageRotation.Rotate0,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts the hierarchical outline (bookmarks) tree for the currently open document.
    /// </summary>
    Task<IReadOnlyList<PdfBookmarkItem>> GetBookmarksAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches all pages of the currently open document for the given query string.
    /// </summary>
    Task<IReadOnlyList<TextSearchMatch>> SearchTextAsync(
        string query,
        bool matchCase = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts interactive AcroForm fields for the specified 0-based page index.
    /// </summary>
    Task<IReadOnlyList<PdfFormField>> GetFormFieldsAsync(
        int pageIndex,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inspects existing native PDF objects (text runs, images, vector paths) on the specified 0-based page index.
    /// </summary>
    Task<IReadOnlyList<PdfPageObjectInfo>> GetPageObjectsAsync(
        int pageIndex,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects PDF text between two PDF-space points on the given 0-based page index.
    /// </summary>
    PdfTextSelection GetTextSelection(int pageIndex, Services.Point2D startPdf, Services.Point2D endPdf);

    /// <summary>
    /// Selects all text and line rectangles on the given 0-based page index (for Ctrl+A).
    /// </summary>
    Task<PdfTextSelection> GetAllPageTextAsync(int pageIndex, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes the currently open document, if any.
    /// </summary>
    void CloseDocument();
}
