using System.Runtime.InteropServices;
using SkiaSharp;

namespace PDFDesk.Desktop.Services;

/// <summary>
/// Loads local PNG/JPEG/WebP images into BGRA8888 pixel buffers via SkiaSharp for PDF insertion.
/// </summary>
public static class ImageLoaderService
{
    public static (byte[] BgraPixels, int Width, int Height) LoadImageAsBgra(string filePath)
    {
        using var decoded = SKBitmap.Decode(filePath)
            ?? throw new InvalidOperationException($"Could not decode image file: '{filePath}'.");

        var targetInfo = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var converted = new SKBitmap(targetInfo);
        using (var canvas = new SKCanvas(converted))
        {
            canvas.DrawBitmap(decoded, 0, 0);
        }

        var pixels = new byte[converted.ByteCount];
        Marshal.Copy(converted.GetPixels(), pixels, 0, pixels.Length);
        return (pixels, converted.Width, converted.Height);
    }
}
