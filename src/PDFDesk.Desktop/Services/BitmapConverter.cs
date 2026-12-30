using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFDesk.Core.Models;

namespace PDFDesk.Desktop.Services;

/// <summary>
/// Converts platform-agnostic BGRA8888 <see cref="RenderedPageBitmap"/> buffers into Avalonia bitmaps,
/// with optional color inversion for dark reading mode.
/// </summary>
public static class BitmapConverter
{
    public static WriteableBitmap ToWriteableBitmap(RenderedPageBitmap rendered, bool invertColors = false)
    {
        var sourcePixels = rendered.BgraPixels;
        if (invertColors)
        {
            sourcePixels = InvertBgraPixels(rendered.BgraPixels);
        }

        var bitmap = new WriteableBitmap(
            new PixelSize(rendered.Width, rendered.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var frameBuffer = bitmap.Lock();

        if (frameBuffer.RowBytes == rendered.Stride)
        {
            Marshal.Copy(sourcePixels, 0, frameBuffer.Address, sourcePixels.Length);
        }
        else
        {
            var rowBytesToCopy = Math.Min(frameBuffer.RowBytes, rendered.Stride);
            for (var y = 0; y < rendered.Height; y++)
            {
                var srcOffset = y * rendered.Stride;
                var dstPtr = IntPtr.Add(frameBuffer.Address, y * frameBuffer.RowBytes);
                Marshal.Copy(sourcePixels, srcOffset, dstPtr, rowBytesToCopy);
            }
        }

        return bitmap;
    }

    private static byte[] InvertBgraPixels(byte[] bgra)
    {
        var inverted = new byte[bgra.Length];
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            inverted[i] = (byte)(255 - bgra[i]);         // B
            inverted[i + 1] = (byte)(255 - bgra[i + 1]); // G
            inverted[i + 2] = (byte)(255 - bgra[i + 2]); // R
            inverted[i + 3] = bgra[i + 3];               // A
        }

        return inverted;
    }
}
