using System.Runtime.InteropServices;
using System.Text;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFiumCore;

namespace PDFDesk.Engines.Pdfium;

/// <summary>
/// PDFium-backed implementation of <see cref="IPdfRenderer"/>.
/// Executes native document loading, rasterization, bookmark extraction, and text search asynchronously on background threads.
/// </summary>
public sealed class PdfiumRenderer : IPdfRenderer
{
    private const int RenderFlagAnnotations = 0x01;
    private const int RenderFlagLcdText = 0x02;
    private const ulong WhiteBackgroundArgb = 0xFFFFFFFF;
    private const ulong FindFlagMatchCase = 0x00000001;
    private const int MaxBookmarkDepth = 16;

    private FpdfDocumentT? _document;
    private int _pageCount;
    private bool _disposed;

    public PdfiumRenderer()
    {
        PdfiumEngineInitializer.EnsureInitialized();
    }

    public bool IsEngineAvailable => PdfiumEngineInitializer.IsInitialized;

    public Task<PdfDocumentInfo> OpenDocumentAsync(
        string filePath,
        string? password = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path must not be empty.", nameof(filePath));
        }

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"PDF file not found: '{filePath}'.", filePath);
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (PdfiumEngineInitializer.NativeLock)
            {
                CloseDocumentUnsafe();

                var doc = fpdfview.FPDF_LoadDocument(filePath, password);
                if (doc is null || doc.__Instance == IntPtr.Zero)
                {
                    var errorCode = fpdfview.FPDF_GetLastError();
                    throw new InvalidOperationException(DescribePdfiumError(errorCode, filePath));
                }

                _document = doc;
                _pageCount = fpdfview.FPDF_GetPageCount(doc);

                return new PdfDocumentInfo(
                    FilePath: filePath,
                    FileName: Path.GetFileName(filePath),
                    PageCount: _pageCount);
            }
        }, cancellationToken);
    }

    public PdfPageSize GetPageSize(int pageIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (PdfiumEngineInitializer.NativeLock)
        {
            EnsureDocumentOpen();
            ValidatePageIndex(pageIndex);

            double width = 0;
            double height = 0;
            var result = fpdfview.FPDF_GetPageSizeByIndex(_document!, pageIndex, ref width, ref height);
            if (result == 0)
            {
                throw new InvalidOperationException($"Failed to read page dimensions for page index {pageIndex}.");
            }

            return new PdfPageSize(width, height, PageRotation.Rotate0);
        }
    }

    public Task<RenderedPageBitmap> RenderPageAsync(
        int pageIndex,
        int pixelWidth,
        int pixelHeight,
        PageRotation rotation = PageRotation.Rotate0,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (pixelWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelWidth), "Pixel width must be greater than zero.");
        }

        if (pixelHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelHeight), "Pixel height must be greater than zero.");
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (PdfiumEngineInitializer.NativeLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureDocumentOpen();
                ValidatePageIndex(pageIndex);

                var page = fpdfview.FPDF_LoadPage(_document!, pageIndex);
                if (page is null || page.__Instance == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"Failed to load page index {pageIndex}.");
                }

                FpdfBitmapT? bitmap = null;
                try
                {
                    bitmap = fpdfview.FPDFBitmapCreate(pixelWidth, pixelHeight, 1);
                    if (bitmap is null || bitmap.__Instance == IntPtr.Zero)
                    {
                        throw new InvalidOperationException($"Failed to allocate PDFium bitmap ({pixelWidth}x{pixelHeight}).");
                    }

                    fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, pixelWidth, pixelHeight, WhiteBackgroundArgb);

                    var pdfiumRotation = rotation switch
                    {
                        PageRotation.Rotate0 => 0,
                        PageRotation.Rotate90 => 1,
                        PageRotation.Rotate180 => 2,
                        PageRotation.Rotate270 => 3,
                        _ => 0
                    };

                    fpdfview.FPDF_RenderPageBitmap(
                        bitmap,
                        page,
                        start_x: 0,
                        start_y: 0,
                        size_x: pixelWidth,
                        size_y: pixelHeight,
                        rotate: pdfiumRotation,
                        flags: RenderFlagAnnotations | RenderFlagLcdText);

                    var bufferPtr = fpdfview.FPDFBitmapGetBuffer(bitmap);
                    var stride = fpdfview.FPDFBitmapGetStride(bitmap);
                    var pixels = new byte[stride * pixelHeight];
                    Marshal.Copy(bufferPtr, pixels, 0, pixels.Length);

                    return new RenderedPageBitmap(pixelWidth, pixelHeight, stride, pixels);
                }
                finally
                {
                    if (bitmap is not null && bitmap.__Instance != IntPtr.Zero)
                    {
                        fpdfview.FPDFBitmapDestroy(bitmap);
                    }

                    fpdfview.FPDF_ClosePage(page);
                }
            }
        }, cancellationToken);
    }

    public Task<IReadOnlyList<PdfBookmarkItem>> GetBookmarksAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Task.Run<IReadOnlyList<PdfBookmarkItem>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (PdfiumEngineInitializer.NativeLock)
            {
                EnsureDocumentOpen();
                return ReadBookmarkChildrenUnsafe(_document!, parent: null, depth: 0, cancellationToken);
            }
        }, cancellationToken);
    }

    public Task<IReadOnlyList<TextSearchMatch>> SearchTextAsync(
        string query,
        bool matchCase = false,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult<IReadOnlyList<TextSearchMatch>>([]);
        }

        // Prepare null-terminated UTF-16LE buffer for PDFium FPDFTextFindStart
        var utf16 = new ushort[query.Length + 1];
        for (var i = 0; i < query.Length; i++)
        {
            utf16[i] = query[i];
        }
        utf16[query.Length] = 0;

        var flags = matchCase ? FindFlagMatchCase : 0UL;

        return Task.Run<IReadOnlyList<TextSearchMatch>>(() =>
        {
            var results = new List<TextSearchMatch>();

            int totalPages;
            lock (PdfiumEngineInitializer.NativeLock)
            {
                EnsureDocumentOpen();
                totalPages = _pageCount;
            }

            for (var pageIndex = 0; pageIndex < totalPages; pageIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                lock (PdfiumEngineInitializer.NativeLock)
                {
                    if (_document is null || _document.__Instance == IntPtr.Zero || pageIndex >= _pageCount)
                    {
                        break;
                    }

                    var page = fpdfview.FPDF_LoadPage(_document, pageIndex);
                    if (page is null || page.__Instance == IntPtr.Zero)
                    {
                        continue;
                    }

                    FpdfTextpageT? textPage = null;
                    FpdfSchhandleT? searchHandle = null;
                    try
                    {
                        textPage = fpdf_text.FPDFTextLoadPage(page);
                        if (textPage is null || textPage.__Instance == IntPtr.Zero)
                        {
                            continue;
                        }

                        var totalChars = fpdf_text.FPDFTextCountChars(textPage);
                        if (totalChars <= 0)
                        {
                            continue;
                        }

                        searchHandle = fpdf_text.FPDFTextFindStart(textPage, ref utf16[0], flags, start_index: 0);
                        if (searchHandle is null || searchHandle.__Instance == IntPtr.Zero)
                        {
                            continue;
                        }

                        while (fpdf_text.FPDFTextFindNext(searchHandle) != 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            var charIndex = fpdf_text.FPDFTextGetSchResultIndex(searchHandle);
                            var charLength = fpdf_text.FPDFTextGetSchCount(searchHandle);
                            if (charLength <= 0)
                            {
                                continue;
                            }

                            var rectCount = fpdf_text.FPDFTextCountRects(textPage, charIndex, charLength);
                            var rects = new List<Rect2D>(Math.Max(0, rectCount));
                            for (var r = 0; r < rectCount; r++)
                            {
                                double left = 0, top = 0, right = 0, bottom = 0;
                                if (fpdf_text.FPDFTextGetRect(textPage, r, ref left, ref top, ref right, ref bottom) != 0)
                                {
                                    var width = Math.Max(0, right - left);
                                    var height = Math.Max(0, top - bottom);
                                    if (width > 0 && height > 0)
                                    {
                                        rects.Add(new Rect2D(left, bottom, width, height));
                                    }
                                }
                            }

                            var snippet = ExtractSnippetUnsafe(textPage, charIndex, charLength, totalChars);
                            results.Add(new TextSearchMatch(pageIndex, charIndex, charLength, snippet, rects));
                        }
                    }
                    finally
                    {
                        if (searchHandle is not null && searchHandle.__Instance != IntPtr.Zero)
                        {
                            fpdf_text.FPDFTextFindClose(searchHandle);
                        }

                        if (textPage is not null && textPage.__Instance != IntPtr.Zero)
                        {
                            fpdf_text.FPDFTextClosePage(textPage);
                        }

                        fpdfview.FPDF_ClosePage(page);
                    }
                }
            }

            return results;
        }, cancellationToken);
    }

    public void CloseDocument()
    {
        lock (PdfiumEngineInitializer.NativeLock)
        {
            CloseDocumentUnsafe();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        CloseDocument();
        _disposed = true;
    }

    private static List<PdfBookmarkItem> ReadBookmarkChildrenUnsafe(
        FpdfDocumentT doc,
        FpdfBookmarkT? parent,
        int depth,
        CancellationToken cancellationToken)
    {
        var list = new List<PdfBookmarkItem>();
        if (depth >= MaxBookmarkDepth)
        {
            return list;
        }

        var current = fpdf_doc.FPDFBookmarkGetFirstChild(doc, parent);
        while (current is not null && current.__Instance != IntPtr.Zero)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var title = ReadBookmarkTitleUnsafe(current);
            var pageIndex = ReadBookmarkPageIndexUnsafe(doc, current);
            var children = ReadBookmarkChildrenUnsafe(doc, current, depth + 1, cancellationToken);

            list.Add(new PdfBookmarkItem(title, pageIndex, children));
            current = fpdf_doc.FPDFBookmarkGetNextSibling(doc, current);
        }

        return list;
    }

    private static string ReadBookmarkTitleUnsafe(FpdfBookmarkT bookmark)
    {
        var byteLength = fpdf_doc.FPDFBookmarkGetTitle(bookmark, IntPtr.Zero, 0);
        if (byteLength <= 2)
        {
            return string.Empty;
        }

        var buffer = Marshal.AllocHGlobal((int)byteLength);
        try
        {
            fpdf_doc.FPDFBookmarkGetTitle(bookmark, buffer, byteLength);
            return Marshal.PtrToStringUni(buffer)?.Trim() ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static int? ReadBookmarkPageIndexUnsafe(FpdfDocumentT doc, FpdfBookmarkT bookmark)
    {
        var dest = fpdf_doc.FPDFBookmarkGetDest(doc, bookmark);
        if (dest is null || dest.__Instance == IntPtr.Zero)
        {
            var action = fpdf_doc.FPDFBookmarkGetAction(bookmark);
            if (action is not null && action.__Instance != IntPtr.Zero)
            {
                dest = fpdf_doc.FPDFActionGetDest(doc, action);
            }
        }

        if (dest is null || dest.__Instance == IntPtr.Zero)
        {
            return null;
        }

        var pageIndex = fpdf_doc.FPDFDestGetDestPageIndex(doc, dest);
        return pageIndex >= 0 ? pageIndex : null;
    }

    private static string ExtractSnippetUnsafe(FpdfTextpageT textPage, int charIndex, int charLength, int totalChars)
    {
        const int contextPadding = 24;
        var start = Math.Max(0, charIndex - contextPadding);
        var end = Math.Min(totalChars, charIndex + charLength + contextPadding);
        var count = end - start;
        if (count <= 0)
        {
            return string.Empty;
        }

        var buffer = new ushort[count + 1];
        var written = fpdf_text.FPDFTextGetText(textPage, start, count, ref buffer[0]);
        if (written <= 1)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(written);
        for (var i = 0; i < written - 1; i++)
        {
            var ch = (char)buffer[i];
            sb.Append(char.IsControl(ch) ? ' ' : ch);
        }

        return sb.ToString().Trim();
    }

    private void CloseDocumentUnsafe()
    {
        if (_document is not null && _document.__Instance != IntPtr.Zero)
        {
            fpdfview.FPDF_CloseDocument(_document);
        }

        _document = null;
        _pageCount = 0;
    }

    private void EnsureDocumentOpen()
    {
        if (_document is null || _document.__Instance == IntPtr.Zero)
        {
            throw new InvalidOperationException("No PDF document is currently open.");
        }
    }

    private void ValidatePageIndex(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= _pageCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex),
                $"Page index {pageIndex} is out of range (0..{_pageCount - 1}).");
        }
    }

    private static string DescribePdfiumError(ulong errorCode, string filePath) => errorCode switch
    {
        2 => $"File could not be opened: '{filePath}'.",
        3 => $"File is not in valid PDF format or is corrupted: '{filePath}'.",
        4 => $"Document is password-protected or the password is incorrect: '{filePath}'.",
        5 => $"Unsupported PDF security scheme: '{filePath}'.",
        6 => $"Page not found or content error in '{filePath}'.",
        _ => $"PDFium failed to open '{filePath}' (error code {errorCode})."
    };
}
