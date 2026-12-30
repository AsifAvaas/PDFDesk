using System.Runtime.InteropServices;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFiumCore;

namespace PDFDesk.Engines.Pdfium;

/// <summary>
/// PDFium-backed implementation of <see cref="IPdfRenderer"/>.
/// Executes native document loading and rasterization asynchronously on background threads.
/// </summary>
public sealed class PdfiumRenderer : IPdfRenderer
{
    private const int RenderFlagAnnotations = 0x01;
    private const int RenderFlagLcdText = 0x02;
    private const ulong WhiteBackgroundArgb = 0xFFFFFFFF;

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
                    // alpha = 1 creates a 4-byte-per-pixel BGRA8888 bitmap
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
