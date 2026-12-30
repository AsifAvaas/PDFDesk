using PDFiumCore;

namespace PDFDesk.Engines.Pdfium;

/// <summary>
/// Thread-safe process-wide initializer and synchronization lock for the native PDFium library.
/// PDFium is not thread-safe for concurrent native calls, so all PDFium operations synchronize on <see cref="NativeLock"/>.
/// </summary>
public static class PdfiumEngineInitializer
{
    internal static readonly Lock NativeLock = new();
    private static bool _isInitialized;

    public static bool IsInitialized
    {
        get
        {
            lock (NativeLock)
            {
                return _isInitialized;
            }
        }
    }

    /// <summary>
    /// Ensures the native PDFium library is loaded and initialized exactly once per process.
    /// </summary>
    public static void EnsureInitialized()
    {
        lock (NativeLock)
        {
            if (_isInitialized)
            {
                return;
            }

            fpdfview.FPDF_InitLibrary();
            _isInitialized = true;
        }
    }
}
