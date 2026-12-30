using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class PdfiumNativeSmokeTests
{
    [Fact]
    public void PdfiumEngine_InitializesNativeLibraryCleanly()
    {
        using var renderer = new PdfiumRenderer();

        Assert.True(PdfiumEngineInitializer.IsInitialized);
        Assert.True(renderer.IsEngineAvailable);
    }
}
