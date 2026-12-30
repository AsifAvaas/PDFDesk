using System.Runtime.InteropServices;
using PDFDesk.Core.Models;
using SkiaSharp;

namespace PDFDesk.Desktop.Services;

/// <summary>
/// Manages local persistent storage and SkiaSharp rasterization for handwritten, typed, and uploaded e-signatures.
/// </summary>
public sealed class SignatureLibraryService
{
    private readonly string _signaturesDir;

    public SignatureLibraryService(string? customDirectory = null)
    {
        _signaturesDir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PDFDesk",
            "Signatures");
        Directory.CreateDirectory(_signaturesDir);
    }

    public IReadOnlyList<SavedSignatureItem> LoadSavedSignatures()
    {
        if (!Directory.Exists(_signaturesDir))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(_signaturesDir, "*.png")
            .Select(path => new FileInfo(path))
            .OrderByDescending(fi => fi.CreationTimeUtc)
            .Select(fi => new SavedSignatureItem(
                Id: Path.GetFileNameWithoutExtension(fi.Name),
                Name: Path.GetFileNameWithoutExtension(fi.Name),
                FilePath: fi.FullName,
                CreatedAtUtc: fi.CreationTimeUtc))
            .ToList();
    }

    public SavedSignatureItem SaveSignatureFromBgra(string displayName, byte[] bgraPixels, int width, int height)
    {
        Directory.CreateDirectory(_signaturesDir);
        var safeName = SanitizeFileName(string.IsNullOrWhiteSpace(displayName) ? "Signature" : displayName);
        var uniqueId = $"{safeName}_{DateTime.UtcNow:yyyyMMdd_HHmmss}";
        var filePath = Path.Combine(_signaturesDir, $"{uniqueId}.png");

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        Marshal.Copy(bgraPixels, 0, bitmap.GetPixels(), Math.Min(bgraPixels.Length, bitmap.ByteCount));

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(filePath);
        data.SaveTo(fs);

        return new SavedSignatureItem(uniqueId, safeName, filePath, DateTime.UtcNow);
    }

    public void DeleteSignature(SavedSignatureItem item)
    {
        if (File.Exists(item.FilePath))
        {
            File.Delete(item.FilePath);
        }
    }

    public static (byte[] BgraPixels, int Width, int Height) RenderTypedSignature(string text, SKColor inkColor)
    {
        const int width = 480;
        const int height = 140;

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);

            using var typeface = ResolveScriptTypeface();
            using var paint = new SKPaint
            {
                Color = inkColor,
                TextSize = 54f,
                Typeface = typeface,
                IsAntialias = true
            };

            var measured = paint.MeasureText(text);
            if (measured > width - 32 && measured > 0)
            {
                paint.TextSize *= (width - 32f) / measured;
                measured = paint.MeasureText(text);
            }

            var x = Math.Max(16f, (width - measured) * 0.5f);
            var y = (height + paint.TextSize * 0.45f) * 0.5f;
            canvas.DrawText(text, x, y, paint);
        }

        var pixels = new byte[bitmap.ByteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return (pixels, width, height);
    }

    public static (byte[] BgraPixels, int Width, int Height) RenderDrawnSignature(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes,
        int canvasWidth,
        int canvasHeight,
        SKColor inkColor)
    {
        var width = Math.Max(120, canvasWidth);
        var height = Math.Max(60, canvasHeight);

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);

            using var paint = new SKPaint
            {
                Color = inkColor,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 3.2f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true
            };

            foreach (var stroke in strokes)
            {
                if (stroke.Count < 2)
                {
                    continue;
                }

                using var path = new SKPath();
                path.MoveTo((float)stroke[0].X, (float)stroke[0].Y);
                for (var i = 1; i < stroke.Count; i++)
                {
                    path.LineTo((float)stroke[i].X, (float)stroke[i].Y);
                }

                canvas.DrawPath(path, paint);
            }
        }

        var pixels = new byte[bitmap.ByteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return (pixels, width, height);
    }

    private static SKTypeface ResolveScriptTypeface()
    {
        string[] candidates = ["Segoe Script", "Lucida Handwriting", "Brush Script MT", "Georgia", "Times New Roman"];
        foreach (var family in candidates)
        {
            var tf = SKTypeface.FromFamilyName(family, SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Italic);
            if (tf is not null && !string.Equals(tf.FamilyName, SKTypeface.Default.FamilyName, StringComparison.OrdinalIgnoreCase))
            {
                return tf;
            }
        }

        return SKTypeface.FromFamilyName(null, SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Italic);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "Signature" : cleaned;
    }
}
