using PDFDesk.Core.Services;

namespace PDFDesk.Core.Models;

/// <summary>
/// Document page layout modes supported by the viewer viewport.
/// </summary>
public enum PdfViewMode
{
    Continuous,
    SinglePage,
    TwoPageSpread
}

/// <summary>
/// Represents an entry in a PDF document's outline / bookmarks tree.
/// </summary>
public sealed record PdfBookmarkItem(
    string Title,
    int? PageIndex,
    IReadOnlyList<PdfBookmarkItem> Children);

/// <summary>
/// Represents a single text search match on a PDF page, including its PDF-space bounding rectangles.
/// </summary>
public sealed record TextSearchMatch(
    int PageIndex,
    int CharIndex,
    int CharLength,
    string Snippet,
    IReadOnlyList<Rect2D> PdfRects);
