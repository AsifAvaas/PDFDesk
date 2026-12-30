using System.Runtime.InteropServices;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using SkiaSharp;

namespace PDFDesk.Desktop.Services;

/// <summary>
/// Exports rasterized PDF pages to PNG or JPEG image files using SkiaSharp.
/// </summary>
public static class ImageExportService
{
    public static void SaveRenderedPage(
        RenderedPageBitmap rendered,
        string outputPath,
        PageImageExportFormat format,
        int jpegQuality = 92)
    {
        var imageInfo = new SKImageInfo(rendered.Width, rendered.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var skBitmap = new SKBitmap(imageInfo);

        var pixelsPtr = skBitmap.GetPixels();
        var dstRowBytes = skBitmap.RowBytes;

        if (dstRowBytes == rendered.Stride)
        {
            Marshal.Copy(rendered.BgraPixels, 0, pixelsPtr, rendered.BgraPixels.Length);
        }
        else
        {
            var copyBytes = Math.Min(dstRowBytes, rendered.Stride);
            for (var y = 0; y < rendered.Height; y++)
            {
                Marshal.Copy(
                    rendered.BgraPixels,
                    y * rendered.Stride,
                    IntPtr.Add(pixelsPtr, y * dstRowBytes),
                    copyBytes);
            }
        }

        using var image = SKImage.FromBitmap(skBitmap);
        var skFormat = format == PageImageExportFormat.Jpeg
            ? SKEncodedImageFormat.Jpeg
            : SKEncodedImageFormat.Png;

        using var encoded = image.Encode(skFormat, format == PageImageExportFormat.Jpeg ? jpegQuality : 100);
        using var fileStream = File.Create(outputPath);
        encoded.SaveTo(fileStream);
    }
}
