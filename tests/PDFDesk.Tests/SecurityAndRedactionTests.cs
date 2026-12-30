using System.Text;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class SecurityAndRedactionTests
{
    [Fact]
    public async Task TrueRedaction_PermanentlyStripsUnderlyingTextAndPreservesOtherContent()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p8_redact_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var srcPath = Path.Combine(dir, "sensitive.pdf");
        var outPath = Path.Combine(dir, "redacted.pdf");

        try
        {
            await File.WriteAllBytesAsync(srcPath, CreatePdfWithSensitiveAndPublicText());

            // Verify sensitive text exists before redaction
            using (var before = new PdfiumRenderer())
            {
                await before.OpenDocumentAsync(srcPath);
                Assert.NotEmpty(await before.SearchTextAsync("SECRET"));
                Assert.NotEmpty(await before.SearchTextAsync("PUBLIC HEADER"));
            }

            // Mark redaction rectangle covering y=500..560 where "SECRET SSN 123-45-6789" lives
            var redaction = new PdfAnnotation
            {
                Type = AnnotationTool.Redaction,
                PdfBounds = new Rect2D(60, 505, 420, 48)
            };

            var editor = new PdfStructuralEditor();
            await editor.SaveWithPagePlanAsync(
                srcPath,
                [new PagePlanEntry(0, Annotations: [redaction])],
                outPath);

            // Reopen and prove sensitive text is permanently unrecoverable while public header remains intact
            using (var after = new PdfiumRenderer())
            {
                await after.OpenDocumentAsync(outPath);
                Assert.Empty(await after.SearchTextAsync("SECRET"));
                Assert.Empty(await after.SearchTextAsync("123-45-6789"));
                Assert.NotEmpty(await after.SearchTextAsync("PUBLIC HEADER"));
            }
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ScrubMetadataAndOptimize_StripsInfoDictionaryAndProducesValidPdf()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p8_meta_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var srcPath = Path.Combine(dir, "with_metadata.pdf");
        var scrubbedPath = Path.Combine(dir, "scrubbed.pdf");
        var optimizedPath = Path.Combine(dir, "optimized.pdf");

        try
        {
            await File.WriteAllBytesAsync(srcPath, CreatePdfWithMetadata());

            var rawBefore = await File.ReadAllTextAsync(srcPath, Encoding.Latin1);
            Assert.Contains("Secret Author Name", rawBefore);
            Assert.Contains("Confidential Internal Title", rawBefore);

            var editor = new PdfStructuralEditor();
            await editor.ScrubMetadataAsync(srcPath, scrubbedPath);

            var rawAfter = await File.ReadAllTextAsync(scrubbedPath, Encoding.Latin1);
            Assert.DoesNotContain("Secret Author Name", rawAfter);
            Assert.DoesNotContain("Confidential Internal Title", rawAfter);

            using (var verify = new PdfiumRenderer())
            {
                var info = await verify.OpenDocumentAsync(scrubbedPath);
                Assert.Equal(1, info.PageCount);
                Assert.NotEmpty(await verify.SearchTextAsync("PUBLIC HEADER"));
            }

            var optResult = await editor.OptimizeAsync(scrubbedPath, optimizedPath);
            Assert.True(optResult.OriginalBytes > 0);
            Assert.True(optResult.OptimizedBytes > 0);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static byte[] CreatePdfWithSensitiveAndPublicText()
    {
        const string contentStream =
            "BT /F1 18 Tf 72 720 Td (PUBLIC HEADER) Tj ET\n" +
            "BT /F1 18 Tf 72 520 Td (SECRET SSN 123-45-6789) Tj ET\n";

        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(contentStream)} >>\nstream\n{contentStream}endstream\nendobj\n",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n"
        };

        return AssemblePdf(objects, infoObjectRef: null);
    }

    private static byte[] CreatePdfWithMetadata()
    {
        const string contentStream = "BT /F1 16 Tf 72 700 Td (PUBLIC HEADER) Tj ET\n";
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(contentStream)} >>\nstream\n{contentStream}endstream\nendobj\n",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
            "6 0 obj\n<< /Author (Secret Author Name) /Title (Confidential Internal Title) /Creator (InternalApp) >>\nendobj\n"
        };

        return AssemblePdf(objects, infoObjectRef: "6 0 R");
    }

    private static byte[] AssemblePdf(string[] objects, string? infoObjectRef)
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(obj);
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Length + 1}\n");
        sb.Append("0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }

        var infoPart = infoObjectRef is not null ? $" /Info {infoObjectRef}" : string.Empty;
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R{infoPart} >>\n");
        sb.Append($"startxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
