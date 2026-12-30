using PDFDesk.Core.Models;

namespace PDFDesk.Core.Interfaces;

/// <summary>
/// Abstraction for loading and rendering PDF documents without UI dependencies.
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
    /// Closes the currently open document, if any.
    /// </summary>
    void CloseDocument();
}
