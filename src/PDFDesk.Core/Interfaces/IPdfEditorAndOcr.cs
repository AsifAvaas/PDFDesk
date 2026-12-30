using PDFDesk.Core.Models;

namespace PDFDesk.Core.Interfaces;

/// <summary>
/// Abstraction for structural and content-level PDF editing (implemented in later phases).
/// </summary>
public interface IPdfEditor
{
    Task SaveAsync(string outputPath, CancellationToken cancellationToken = default);
    Task MergeAsync(IReadOnlyList<string> inputPaths, string outputPath, CancellationToken cancellationToken = default);
    Task SplitAsync(string inputPath, IReadOnlyList<int> pageIndices, string outputPath, CancellationToken cancellationToken = default);
    Task RotatePagesAsync(string inputPath, IReadOnlyList<int> pageIndices, PageRotation rotation, string outputPath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Abstraction for offline OCR text recognition on scanned PDF pages (implemented in Phase 7).
/// </summary>
public interface IOcrEngine
{
    bool IsAvailable { get; }
    Task<string> RecognizePageAsync(RenderedPageBitmap pageImage, string language = "eng", CancellationToken cancellationToken = default);
}
