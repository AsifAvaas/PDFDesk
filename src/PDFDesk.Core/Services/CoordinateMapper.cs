using PDFDesk.Core.Models;

namespace PDFDesk.Core.Services;

/// <summary>
/// Represents a 2D point in either PDF space (points, bottom-left origin)
/// or Canvas space (DIPs/pixels, top-left origin).
/// </summary>
public readonly record struct Point2D(double X, double Y);

/// <summary>
/// Represents a 2D size in DIPs or pixels.
/// </summary>
public readonly record struct Size2D(double Width, double Height);

/// <summary>
/// Represents an axis-aligned rectangle defined by its origin and size.
/// </summary>
public readonly record struct Rect2D(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>
/// Converts coordinates, dimensions, and rectangles between PDF space
/// (bottom-left origin, 72 DPI points) and UI canvas space
/// (top-left origin, DIPs at configurable DPI and zoom).
/// </summary>
public sealed class CoordinateMapper
{
    public const double PdfPointsPerInch = 72.0;
    public const double DefaultDipDpi = 96.0;

    /// <summary>
    /// Computes the scale factor from PDF points (72 DPI) to UI DIPs/pixels.
    /// </summary>
    public static double GetScaleFactor(double zoom = 1.0, double dpi = DefaultDipDpi)
    {
        if (zoom <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(zoom), "Zoom must be greater than zero.");
        }

        if (dpi <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI must be greater than zero.");
        }

        return (dpi / PdfPointsPerInch) * zoom;
    }

    /// <summary>
    /// Returns the rendered canvas size in DIPs (accounting for rotation, zoom, and DPI).
    /// </summary>
    public Size2D GetCanvasSize(PdfPageSize pageSize, double zoom = 1.0, double dpi = DefaultDipDpi)
    {
        var scale = GetScaleFactor(zoom, dpi);
        return pageSize.Rotation is PageRotation.Rotate90 or PageRotation.Rotate270
            ? new Size2D(pageSize.HeightPoints * scale, pageSize.WidthPoints * scale)
            : new Size2D(pageSize.WidthPoints * scale, pageSize.HeightPoints * scale);
    }

    /// <summary>
    /// Returns integer bitmap pixel dimensions for rasterizing a page.
    /// </summary>
    public (int PixelWidth, int PixelHeight) GetPixelSize(
        PdfPageSize pageSize,
        double zoom = 1.0,
        double dpi = DefaultDipDpi,
        double displayScale = 1.0)
    {
        if (displayScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(displayScale), "Display scale must be greater than zero.");
        }

        var canvasSize = GetCanvasSize(pageSize, zoom, dpi);
        var width = Math.Max(1, (int)Math.Round(canvasSize.Width * displayScale));
        var height = Math.Max(1, (int)Math.Round(canvasSize.Height * displayScale));
        return (width, height);
    }

    /// <summary>
    /// Converts a point from PDF space (bottom-left origin, points) to UI canvas space (top-left origin, DIPs).
    /// </summary>
    public Point2D PdfToCanvas(Point2D pdfPoint, PdfPageSize pageSize, double zoom = 1.0, double dpi = DefaultDipDpi)
    {
        var scale = GetScaleFactor(zoom, dpi);
        var w = pageSize.WidthPoints;
        var h = pageSize.HeightPoints;

        var (rx, ry) = pageSize.Rotation switch
        {
            PageRotation.Rotate0 => (pdfPoint.X, h - pdfPoint.Y),
            PageRotation.Rotate90 => (pdfPoint.Y, pdfPoint.X),
            PageRotation.Rotate180 => (w - pdfPoint.X, pdfPoint.Y),
            PageRotation.Rotate270 => (h - pdfPoint.Y, w - pdfPoint.X),
            _ => throw new ArgumentOutOfRangeException(nameof(pageSize), $"Unsupported rotation: {pageSize.Rotation}")
        };

        return new Point2D(rx * scale, ry * scale);
    }

    /// <summary>
    /// Converts a point from UI canvas space (top-left origin, DIPs) back to PDF space (bottom-left origin, points).
    /// </summary>
    public Point2D CanvasToPdf(Point2D canvasPoint, PdfPageSize pageSize, double zoom = 1.0, double dpi = DefaultDipDpi)
    {
        var scale = GetScaleFactor(zoom, dpi);
        var rx = canvasPoint.X / scale;
        var ry = canvasPoint.Y / scale;
        var w = pageSize.WidthPoints;
        var h = pageSize.HeightPoints;

        var (x, y) = pageSize.Rotation switch
        {
            PageRotation.Rotate0 => (rx, h - ry),
            PageRotation.Rotate90 => (ry, rx),
            PageRotation.Rotate180 => (w - rx, ry),
            PageRotation.Rotate270 => (w - ry, h - rx),
            _ => throw new ArgumentOutOfRangeException(nameof(pageSize), $"Unsupported rotation: {pageSize.Rotation}")
        };

        return new Point2D(x, y);
    }

    /// <summary>
    /// Converts a rectangle in PDF space (X=left, Y=bottom, Width, Height) to a normalized top-left UI canvas rectangle.
    /// </summary>
    public Rect2D PdfRectToCanvas(Rect2D pdfRect, PdfPageSize pageSize, double zoom = 1.0, double dpi = DefaultDipDpi)
    {
        var p1 = PdfToCanvas(new Point2D(pdfRect.X, pdfRect.Y), pageSize, zoom, dpi);
        var p2 = PdfToCanvas(new Point2D(pdfRect.Right, pdfRect.Bottom), pageSize, zoom, dpi);

        var minX = Math.Min(p1.X, p2.X);
        var minY = Math.Min(p1.Y, p2.Y);
        var maxX = Math.Max(p1.X, p2.X);
        var maxY = Math.Max(p1.Y, p2.Y);

        return new Rect2D(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>
    /// Converts a rectangle in UI canvas space (X=left, Y=top, Width, Height) back to a normalized PDF-space rectangle.
    /// </summary>
    public Rect2D CanvasRectToPdf(Rect2D canvasRect, PdfPageSize pageSize, double zoom = 1.0, double dpi = DefaultDipDpi)
    {
        var p1 = CanvasToPdf(new Point2D(canvasRect.Left, canvasRect.Top), pageSize, zoom, dpi);
        var p2 = CanvasToPdf(new Point2D(canvasRect.Right, canvasRect.Bottom), pageSize, zoom, dpi);

        var minX = Math.Min(p1.X, p2.X);
        var minY = Math.Min(p1.Y, p2.Y);
        var maxX = Math.Max(p1.X, p2.X);
        var maxY = Math.Max(p1.Y, p2.Y);

        return new Rect2D(minX, minY, maxX - minX, maxY - minY);
    }
}
