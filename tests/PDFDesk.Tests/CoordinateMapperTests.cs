using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Tests;

public sealed class CoordinateMapperTests
{
    private readonly CoordinateMapper _mapper = new();
    private const double Tolerance = 1e-6;

    [Fact]
    public void PdfToCanvas_Unrotated_ConvertsBottomLeftOriginToTopLeft()
    {
        // Standard US Letter: 612 x 792 pt at 72 DPI (scale = 1.0)
        var page = new PdfPageSize(612, 792, PageRotation.Rotate0);

        // PDF bottom-left (0, 0) -> Canvas bottom-left (0, 792)
        var bottomLeft = _mapper.PdfToCanvas(new Point2D(0, 0), page, zoom: 1.0, dpi: 72.0);
        Assert.Equal(0, bottomLeft.X, Tolerance);
        Assert.Equal(792, bottomLeft.Y, Tolerance);

        // PDF top-left (0, 792) -> Canvas top-left (0, 0)
        var topLeft = _mapper.PdfToCanvas(new Point2D(0, 792), page, zoom: 1.0, dpi: 72.0);
        Assert.Equal(0, topLeft.X, Tolerance);
        Assert.Equal(0, topLeft.Y, Tolerance);
    }

    [Fact]
    public void GetCanvasSize_AppliesDpiZoomAndRotation()
    {
        var upright = new PdfPageSize(600, 800, PageRotation.Rotate0);
        var sizeAt96Dpi = _mapper.GetCanvasSize(upright, zoom: 1.5, dpi: 96.0);
        // scale = (96/72) * 1.5 = 2.0
        Assert.Equal(1200, sizeAt96Dpi.Width, Tolerance);
        Assert.Equal(1600, sizeAt96Dpi.Height, Tolerance);

        var rotated90 = upright with { Rotation = PageRotation.Rotate90 };
        var sizeRotated = _mapper.GetCanvasSize(rotated90, zoom: 1.5, dpi: 96.0);
        Assert.Equal(1600, sizeRotated.Width, Tolerance);
        Assert.Equal(1200, sizeRotated.Height, Tolerance);
    }

    [Theory]
    [InlineData(PageRotation.Rotate0, 1.0, 72.0)]
    [InlineData(PageRotation.Rotate90, 1.0, 96.0)]
    [InlineData(PageRotation.Rotate180, 1.5, 96.0)]
    [InlineData(PageRotation.Rotate270, 2.0, 144.0)]
    public void PdfToCanvas_AndBack_RoundTripsExactly(PageRotation rotation, double zoom, double dpi)
    {
        var page = new PdfPageSize(612, 792, rotation);
        var original = new Point2D(123.45, 567.89);

        var canvas = _mapper.PdfToCanvas(original, page, zoom, dpi);
        var roundTrip = _mapper.CanvasToPdf(canvas, page, zoom, dpi);

        Assert.Equal(original.X, roundTrip.X, Tolerance);
        Assert.Equal(original.Y, roundTrip.Y, Tolerance);
    }

    [Theory]
    [InlineData(PageRotation.Rotate0)]
    [InlineData(PageRotation.Rotate90)]
    [InlineData(PageRotation.Rotate180)]
    [InlineData(PageRotation.Rotate270)]
    public void PdfRectToCanvas_AndBack_RoundTripsExactly(PageRotation rotation)
    {
        var page = new PdfPageSize(595, 842, rotation);
        var pdfRect = new Rect2D(72, 100, 200, 150);

        var canvasRect = _mapper.PdfRectToCanvas(pdfRect, page, zoom: 1.25, dpi: 96.0);
        Assert.True(canvasRect.Width > 0);
        Assert.True(canvasRect.Height > 0);

        var roundTrip = _mapper.CanvasRectToPdf(canvasRect, page, zoom: 1.25, dpi: 96.0);
        Assert.Equal(pdfRect.X, roundTrip.X, Tolerance);
        Assert.Equal(pdfRect.Y, roundTrip.Y, Tolerance);
        Assert.Equal(pdfRect.Width, roundTrip.Width, Tolerance);
        Assert.Equal(pdfRect.Height, roundTrip.Height, Tolerance);
    }

    [Fact]
    public void GetPixelSize_AccountsForDisplayScale()
    {
        var page = new PdfPageSize(72, 144, PageRotation.Rotate0);
        var (pxW, pxH) = _mapper.GetPixelSize(page, zoom: 1.0, dpi: 96.0, displayScale: 2.0);
        Assert.Equal(192, pxW);
        Assert.Equal(384, pxH);
    }

    [Fact]
    public void InvalidZoomOrDpi_ThrowsArgumentOutOfRangeException()
    {
        var page = new PdfPageSize(612, 792);
        Assert.Throws<ArgumentOutOfRangeException>(() => _mapper.GetCanvasSize(page, zoom: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _mapper.GetCanvasSize(page, zoom: 1.0, dpi: -10));
        Assert.Throws<ArgumentOutOfRangeException>(() => _mapper.GetPixelSize(page, displayScale: 0));
    }
}
