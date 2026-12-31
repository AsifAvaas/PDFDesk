using System.Runtime.InteropServices;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Engines.Qpdf;
using PDFiumCore;

namespace PDFDesk.Engines.Pdfium;

/// <summary>
/// Structural PDF editor combining optional <c>qpdf</c> CLI execution with a built-in,
/// zero-watermark PDFium (<c>fpdf_edit</c> + <c>fpdf_ppo</c> + <c>fpdf_save</c>) engine
/// so all Phase 4 page operations work out of the box with zero external dependencies.
/// </summary>
public sealed class PdfStructuralEditor : IPdfEditor
{
    private readonly QpdfCliRunner _qpdf = new();

    public PdfStructuralEditor()
    {
        PdfiumEngineInitializer.EnsureInitialized();
    }

    public bool IsQpdfAvailable => _qpdf.IsAvailable;

    public async Task SaveWithPagePlanAsync(
        string sourcePath,
        IReadOnlyList<PagePlanEntry> pagePlan,
        string outputPath,
        string? password = null,
        DocumentOverlayOptions? overlayOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException($"Source PDF not found: '{sourcePath}'.", sourcePath);
        }

        if (pagePlan.Count == 0)
        {
            throw new InvalidOperationException("Cannot save a PDF document with zero pages.");
        }

        var fullSource = Path.GetFullPath(sourcePath);
        var fullOutput = Path.GetFullPath(outputPath);
        var outputDir = Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath();
        Directory.CreateDirectory(outputDir);

        // Always write to a temp file first so in-place Save never corrupts the source if anything fails
        var tempOutput = Path.Combine(outputDir, $".pdfdesk_tmp_{Guid.NewGuid():N}.pdf");

        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                lock (PdfiumEngineInitializer.NativeLock)
                {
                    var srcDoc = fpdfview.FPDF_LoadDocument(fullSource, password);
                    if (srcDoc is null || srcDoc.__Instance == IntPtr.Zero)
                    {
                        throw new InvalidOperationException($"Failed to open source PDF '{fullSource}' for saving.");
                    }

                    var destDoc = fpdf_edit.FPDF_CreateNewDocument();
                    if (destDoc is null || destDoc.__Instance == IntPtr.Zero)
                    {
                        fpdfview.FPDF_CloseDocument(srcDoc);
                        throw new InvalidOperationException("Failed to create destination PDF document.");
                    }

                    try
                    {
                        var destIndex = 0;
                        foreach (var entry in pagePlan)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            if (entry.SourcePageIndex is { } srcIdx)
                            {
                                // PDFium FPDF_ImportPages uses 1-based page numbers
                                var ok = fpdf_ppo.FPDF_ImportPages(destDoc, srcDoc, (srcIdx + 1).ToString(), destIndex);
                                if (ok == 0)
                                {
                                    throw new InvalidOperationException($"Failed to import source page {srcIdx + 1}.");
                                }

                                if (entry.AddedRotation != PageRotation.Rotate0)
                                {
                                    ApplyAdditionalRotationUnsafe(destDoc, destIndex, entry.AddedRotation);
                                }
                            }
                            else
                            {
                                var blankPage = fpdf_edit.FPDFPageNew(
                                    destDoc,
                                    destIndex,
                                    entry.BlankWidthPoints,
                                    entry.BlankHeightPoints);
                                if (blankPage is null || blankPage.__Instance == IntPtr.Zero)
                                {
                                    throw new InvalidOperationException($"Failed to insert blank page at index {destIndex}.");
                                }

                                fpdfview.FPDF_ClosePage(blankPage);
                            }

                            // Persist object edits, OCR text layer, annotations, form fields, and document overlays
                            if (entry.ObjectEdits is { Count: > 0 } ||
                                entry.OcrOverlay is not null ||
                                entry.Annotations is { Count: > 0 } ||
                                entry.FormFields is { Count: > 0 } ||
                                overlayOptions is { HasAnyOverlay: true })
                            {
                                var destPage = fpdfview.FPDF_LoadPage(destDoc, destIndex);
                                if (destPage is not null && destPage.__Instance != IntPtr.Zero)
                                {
                                    try
                                    {
                                        PdfAnnotationWriter.ApplyAnnotationsAndOverlaysUnsafe(
                                            destDoc,
                                            destPage,
                                            pageNumberOneBased: destIndex + 1,
                                            totalPages: pagePlan.Count,
                                            entry.Annotations,
                                            overlayOptions,
                                            entry.FormFields,
                                            entry.FlattenForms,
                                            entry.ObjectEdits,
                                            entry.OcrOverlay);
                                    }
                                    finally
                                    {
                                        fpdfview.FPDF_ClosePage(destPage);
                                    }
                                }
                            }

                            destIndex++;
                        }

                        SaveDocumentToFileUnsafe(destDoc, tempOutput);
                    }
                    finally
                    {
                        fpdfview.FPDF_CloseDocument(destDoc);
                        fpdfview.FPDF_CloseDocument(srcDoc);
                    }
                }
            }, cancellationToken);

            File.Move(tempOutput, fullOutput, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempOutput))
            {
                try { File.Delete(tempOutput); } catch { /* ignore */ }
            }
        }
    }

    public async Task MergeAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (inputPaths.Count < 2)
        {
            throw new ArgumentException("At least two PDF files are required to merge.", nameof(inputPaths));
        }

        foreach (var path in inputPaths)
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Input PDF not found: '{path}'.", path);
            }
        }

        var fullOutput = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath());

        if (_qpdf.IsAvailable)
        {
            var args = new List<string> { "--empty", "--pages" };
            foreach (var input in inputPaths)
            {
                args.Add(Path.GetFullPath(input));
                args.Add("1-z");
            }
            args.Add("--");
            args.Add(fullOutput);

            await _qpdf.RunAsync(args, cancellationToken);
            return;
        }

        var tempOutput = Path.Combine(
            Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath(),
            $".pdfdesk_merge_{Guid.NewGuid():N}.pdf");

        try
        {
            await Task.Run(() =>
            {
                lock (PdfiumEngineInitializer.NativeLock)
                {
                    var destDoc = fpdf_edit.FPDF_CreateNewDocument();
                    if (destDoc is null || destDoc.__Instance == IntPtr.Zero)
                    {
                        throw new InvalidOperationException("Failed to create merged PDF document.");
                    }

                    try
                    {
                        var destIndex = 0;
                        foreach (var input in inputPaths)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var srcDoc = fpdfview.FPDF_LoadDocument(Path.GetFullPath(input), null);
                            if (srcDoc is null || srcDoc.__Instance == IntPtr.Zero)
                            {
                                throw new InvalidOperationException($"Failed to open '{input}' for merging.");
                            }

                            try
                            {
                                var count = fpdfview.FPDF_GetPageCount(srcDoc);
                                if (count > 0)
                                {
                                    var ok = fpdf_ppo.FPDF_ImportPages(destDoc, srcDoc, null, destIndex);
                                    if (ok == 0)
                                    {
                                        throw new InvalidOperationException($"Failed to import pages from '{input}'.");
                                    }

                                    destIndex += count;
                                }
                            }
                            finally
                            {
                                fpdfview.FPDF_CloseDocument(srcDoc);
                            }
                        }

                        SaveDocumentToFileUnsafe(destDoc, tempOutput);
                    }
                    finally
                    {
                        fpdfview.FPDF_CloseDocument(destDoc);
                    }
                }
            }, cancellationToken);

            File.Move(tempOutput, fullOutput, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempOutput))
            {
                try { File.Delete(tempOutput); } catch { /* ignore */ }
            }
        }
    }

    public async Task SplitAsync(
        string inputPath,
        IReadOnlyList<int> pageIndices,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (pageIndices.Count == 0)
        {
            throw new ArgumentException("At least one page index is required to extract.", nameof(pageIndices));
        }

        if (_qpdf.IsAvailable)
        {
            var fullInput = Path.GetFullPath(inputPath);
            var fullOutput = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath());

            var oneBasedRange = string.Join(",", pageIndices.Select(i => i + 1));
            await _qpdf.RunAsync(
                [fullInput, "--pages", fullInput, oneBasedRange, "--", fullOutput],
                cancellationToken);
            return;
        }

        var plan = pageIndices.Select(i => new PagePlanEntry(i)).ToList();
        await SaveWithPagePlanAsync(inputPath, plan, outputPath, password: null, overlayOptions: null, cancellationToken: cancellationToken);
    }

    public async Task ScrubMetadataAsync(
        string inputPath,
        string outputPath,
        string? password = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            throw new FileNotFoundException($"Input PDF not found: '{inputPath}'.", inputPath);
        }

        var fullInput = Path.GetFullPath(inputPath);
        var fullOutput = Path.GetFullPath(outputPath);
        var outDir = Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath();
        Directory.CreateDirectory(outDir);
        var tempOutput = Path.Combine(outDir, $".pdfdesk_scrub_{Guid.NewGuid():N}.pdf");

        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                lock (PdfiumEngineInitializer.NativeLock)
                {
                    var srcDoc = fpdfview.FPDF_LoadDocument(fullInput, password);
                    if (srcDoc is null || srcDoc.__Instance == IntPtr.Zero)
                    {
                        throw new InvalidOperationException($"Failed to open '{fullInput}' for metadata scrubbing.");
                    }

                    // Importing pages into a brand-new PDF document strips /Info (Author, Title, Creator, Producer, Dates) & XMP metadata
                    var cleanDoc = fpdf_edit.FPDF_CreateNewDocument();
                    if (cleanDoc is null || cleanDoc.__Instance == IntPtr.Zero)
                    {
                        fpdfview.FPDF_CloseDocument(srcDoc);
                        throw new InvalidOperationException("Failed to create clean destination PDF.");
                    }

                    try
                    {
                        var pageCount = fpdfview.FPDF_GetPageCount(srcDoc);
                        if (pageCount > 0)
                        {
                            var ok = fpdf_ppo.FPDF_ImportPages(cleanDoc, srcDoc, null, 0);
                            if (ok == 0)
                            {
                                throw new InvalidOperationException("Failed to import pages while scrubbing metadata.");
                            }
                        }

                        SaveDocumentToFileUnsafe(cleanDoc, tempOutput);
                    }
                    finally
                    {
                        fpdfview.FPDF_CloseDocument(cleanDoc);
                        fpdfview.FPDF_CloseDocument(srcDoc);
                    }
                }
            }, cancellationToken);

            File.Move(tempOutput, fullOutput, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempOutput))
            {
                try { File.Delete(tempOutput); } catch { /* ignore */ }
            }
        }
    }

    public async Task<PdfOptimizationResult> OptimizeAsync(
        string inputPath,
        string outputPath,
        string? password = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            throw new FileNotFoundException($"Input PDF not found: '{inputPath}'.", inputPath);
        }

        var fullInput = Path.GetFullPath(inputPath);
        var fullOutput = Path.GetFullPath(outputPath);
        var originalBytes = new FileInfo(fullInput).Length;

        if (_qpdf.IsAvailable)
        {
            var args = new List<string>();
            if (!string.IsNullOrEmpty(password))
            {
                args.Add($"--password={password}");
            }

            args.Add("--object-streams=generate");
            args.Add("--recompress-flate");
            args.Add("--linearize");
            args.Add(fullInput);
            args.Add(fullOutput);

            await _qpdf.RunAsync(args, cancellationToken);
        }
        else
        {
            // Rebuild cleanly via PDFium, stripping unused/dead incremental-save objects & metadata
            await ScrubMetadataAsync(fullInput, fullOutput, password, cancellationToken);

            // Never bloat an already maximally compressed PDF when qpdf is unavailable
            if (new FileInfo(fullOutput).Length > originalBytes &&
                !string.Equals(fullInput, fullOutput, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(fullInput, fullOutput, overwrite: true);
            }
        }

        var optimizedBytes = new FileInfo(fullOutput).Length;
        return new PdfOptimizationResult(originalBytes, optimizedBytes);
    }

    public async Task EncryptAsync(
        string inputPath,
        string outputPath,
        PdfSecurityOptions securityOptions,
        CancellationToken cancellationToken = default)
    {
        if (!_qpdf.IsAvailable)
        {
            throw new InvalidOperationException(
                "AES-256 encryption requires the 'qpdf' CLI tool on PATH or alongside PDFDesk.exe.");
        }

        var fullInput = Path.GetFullPath(inputPath);
        var fullOutput = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath());

        var printMode = securityOptions.AllowPrint ? "full" : "none";
        var extractMode = securityOptions.AllowCopy ? "y" : "n";
        var modifyMode = securityOptions.AllowModify ? "all" : "none";

        await _qpdf.RunAsync(
            [
                "--encrypt",
                securityOptions.UserPassword,
                string.IsNullOrEmpty(securityOptions.OwnerPassword) ? securityOptions.UserPassword : securityOptions.OwnerPassword,
                "256",
                $"--print={printMode}",
                $"--extract={extractMode}",
                $"--modify={modifyMode}",
                "--",
                fullInput,
                fullOutput
            ],
            cancellationToken);
    }

    public async Task DecryptAsync(
        string inputPath,
        string outputPath,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (!_qpdf.IsAvailable)
        {
            throw new InvalidOperationException(
                "PDF decryption requires the 'qpdf' CLI tool on PATH or alongside PDFDesk.exe.");
        }

        var fullInput = Path.GetFullPath(inputPath);
        var fullOutput = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput) ?? Path.GetTempPath());

        await _qpdf.RunAsync(
            ["--decrypt", $"--password={password}", fullInput, fullOutput],
            cancellationToken);
    }

    private static void ApplyAdditionalRotationUnsafe(FpdfDocumentT doc, int pageIndex, PageRotation addedRotation)
    {
        var page = fpdfview.FPDF_LoadPage(doc, pageIndex);
        if (page is null || page.__Instance == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var current = fpdf_edit.FPDFPageGetRotation(page);
            var delta = addedRotation switch
            {
                PageRotation.Rotate90 => 1,
                PageRotation.Rotate180 => 2,
                PageRotation.Rotate270 => 3,
                _ => 0
            };

            var combined = (current + delta) % 4;
            fpdf_edit.FPDFPageSetRotation(page, combined);
        }
        finally
        {
            fpdfview.FPDF_ClosePage(page);
        }
    }

    private static void SaveDocumentToFileUnsafe(FpdfDocumentT doc, string filePath)
    {
        using var stream = File.Create(filePath);
        var writer = new FPDF_FILEWRITE_
        {
            Version = 1,
            WriteBlock = (_, dataPtr, size) =>
            {
                if (size == 0)
                {
                    return 1;
                }

                var buffer = new byte[size];
                Marshal.Copy(dataPtr, buffer, 0, (int)size);
                stream.Write(buffer, 0, buffer.Length);
                return 1;
            }
        };

        var saved = fpdf_save.FPDF_SaveAsCopy(doc, writer, 0);
        if (saved == 0)
        {
            throw new InvalidOperationException($"PDFium failed to save PDF to '{filePath}'.");
        }
    }
}
