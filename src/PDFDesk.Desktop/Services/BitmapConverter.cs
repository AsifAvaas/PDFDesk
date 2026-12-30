using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFDesk.Core.Models;

namespace PDFDesk.Desktop.Services;

/// <summary>
/// Converts platform-agnostic BGRA8888 <see cref="RenderedPageBitmap"/> buffers into Avalonia bitmaps.
/// </summary>
public static class BitmapConverter
{
    public static WriteableBitmap ToWriteableBitmap(RenderedPageBitmap rendered)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(rendered.Width, rendered.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var frameBuffer = bitmap.Lock();

        if (frameBuffer.RowBytes == rendered.Stride)
        {
            Marshal.Copy(rendered.BgraPixels, 0, frameBuffer.Address, rendered.BgraPixels.Length);
        }
        else
        {
            var rowBytesToCopy = Math.Min(frameBuffer.RowBytes, rendered.Stride);
            for (var y = 0; y < rendered.Height; y++)
            {
                var srcOffset = y * rendered.Stride;
                var dstPtr = IntPtr.Add(frameBuffer.Address, y * frameBuffer.RowBytes);
                Marshal.Copy(rendered.BgraPixels, srcOffset, dstPtr, rowBytesToCopy);
            }
        }

        return bitmap;
    }
}
