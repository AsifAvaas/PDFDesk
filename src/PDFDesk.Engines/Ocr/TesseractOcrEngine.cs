using System.Diagnostics;
using System.Globalization;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Engines.Ocr;

/// <summary>
/// Offline Tesseract OCR engine implementing <see cref="IOcrEngine"/>.
/// Runs Tesseract asynchronously with TSV output to extract both full text and per-word bounding boxes.
/// </summary>
public sealed class TesseractOcrEngine : IOcrEngine
{
    private readonly string? _tesseractPath;

    public TesseractOcrEngine()
    {
        _tesseractPath = LocateTesseractExecutable();
    }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_tesseractPath);

    public async Task<string> RecognizePageAsync(
        RenderedPageBitmap pageImage,
        string language = "eng",
        CancellationToken cancellationToken = default)
    {
        var result = await RecognizePageWithBoxesAsync(pageImage, language, cancellationToken);
        return result.FullText;
    }

    public async Task<OcrPageResult> RecognizePageWithBoxesAsync(
        RenderedPageBitmap pageImage,
        string language = "eng",
        CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(_tesseractPath))
        {
            throw new InvalidOperationException(
                "Tesseract OCR is not installed or not found on PATH. Install Tesseract OCR to enable offline scanning.");
        }

        var tempBmpPath = Path.Combine(Path.GetTempPath(), $"pdfdesk_ocr_{Guid.NewGuid():N}.bmp");
        try
        {
            await Task.Run(() => WriteBgraAsBmp(pageImage, tempBmpPath), cancellationToken);

            var psi = new ProcessStartInfo
            {
                FileName = _tesseractPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(tempBmpPath);
            psi.ArgumentList.Add("stdout");
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add(string.IsNullOrWhiteSpace(language) ? "eng" : language);
            psi.ArgumentList.Add("--psm");
            psi.ArgumentList.Add("3");
            psi.ArgumentList.Add("tsv");

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start Tesseract OCR process.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var tsv = await stdoutTask;
            var stderr = await stderrTask;

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Tesseract OCR failed (exit {process.ExitCode}): {stderr.Trim()}");
            }

            return ParseTsvOutput(tsv, pageImage.Width, pageImage.Height);
        }
        finally
        {
            if (File.Exists(tempBmpPath))
            {
                try { File.Delete(tempBmpPath); } catch { /* ignore */ }
            }
        }
    }

    /// <summary>
    /// Parses Tesseract TSV output into structured word bounding boxes and full text.
    /// </summary>
    public static OcrPageResult ParseTsvOutput(string tsv, int imageWidth, int imageHeight)
    {
        var words = new List<OcrWordBox>();
        var lines = tsv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        for (var i = 1; i < lines.Length; i++) // skip header row
        {
            var cols = lines[i].Split('\t');
            if (cols.Length < 12)
            {
                continue;
            }

            var text = cols[11].Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (!double.TryParse(cols[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var left) ||
                !double.TryParse(cols[7], NumberStyles.Float, CultureInfo.InvariantCulture, out var top) ||
                !double.TryParse(cols[8], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) ||
                !double.TryParse(cols[9], NumberStyles.Float, CultureInfo.InvariantCulture, out var height))
            {
                continue;
            }

            double.TryParse(cols[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var conf);
            if (width <= 0 || height <= 0 || conf < 0)
            {
                continue;
            }

            words.Add(new OcrWordBox(text, new Rect2D(left, top, width, height), conf));
        }

        var fullText = string.Join(" ", words.Select(w => w.Text));
        return new OcrPageResult(fullText, words, imageWidth, imageHeight);
    }

    /// <summary>
    /// Writes a BGRA8888 <see cref="RenderedPageBitmap"/> directly to an uncompressed 32-bit BMP file
    /// (top-down height) with zero external imaging dependencies.
    /// </summary>
    private static void WriteBgraAsBmp(RenderedPageBitmap bmp, string filePath)
    {
        var rowBytes = bmp.Width * 4;
        var pixelDataSize = rowBytes * bmp.Height;
        var fileSize = 54 + pixelDataSize;

        using var fs = File.Create(filePath);
        using var bw = new BinaryWriter(fs);

        // BITMAPFILEHEADER (14 bytes)
        bw.Write((byte)'B');
        bw.Write((byte)'M');
        bw.Write(fileSize);
        bw.Write(0);
        bw.Write(54);

        // BITMAPINFOHEADER (40 bytes)
        bw.Write(40);
        bw.Write(bmp.Width);
        bw.Write(-bmp.Height); // negative height = top-down DIB matching PDFium row order
        bw.Write((short)1);    // planes
        bw.Write((short)32);   // 32-bit BGRA
        bw.Write(0);           // BI_RGB uncompressed
        bw.Write(pixelDataSize);
        bw.Write(2835);        // ~72 DPI X
        bw.Write(2835);        // ~72 DPI Y
        bw.Write(0);
        bw.Write(0);

        if (bmp.Stride == rowBytes)
        {
            bw.Write(bmp.BgraPixels, 0, pixelDataSize);
        }
        else
        {
            for (var y = 0; y < bmp.Height; y++)
            {
                bw.Write(bmp.BgraPixels, y * bmp.Stride, rowBytes);
            }
        }
    }

    private static string? LocateTesseractExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract";

        // 1. Check next to app binary
        var local = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(local))
        {
            return local;
        }

        // 2. Check standard Windows installation path
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Tesseract-OCR",
                "tesseract.exe");
            if (File.Exists(programFiles))
            {
                return programFiles;
            }
        }

        // 3. Check PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                }
            }
        }

        return null;
    }
}
