using System.Text;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class PdfiumRendererIntegrationTests
{
    [Fact]
    public async Task OpenAndRenderPage_ValidPdf_ProducesExpectedDimensionsAndPixels()
    {
        var tempPdfPath = Path.Combine(Path.GetTempPath(), $"pdfdesk_test_{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(tempPdfPath, CreateSamplePdfWithTextAndBookmark());

            using var renderer = new PdfiumRenderer();
            var info = await renderer.OpenDocumentAsync(tempPdfPath);

            Assert.Equal(1, info.PageCount);
            Assert.Equal(Path.GetFileName(tempPdfPath), info.FileName);

            var pageSize = renderer.GetPageSize(0);
            Assert.Equal(612, pageSize.WidthPoints, 1e-3);
            Assert.Equal(792, pageSize.HeightPoints, 1e-3);

            var rendered = await renderer.RenderPageAsync(0, pixelWidth: 153, pixelHeight: 198);
            Assert.Equal(153, rendered.Width);
            Assert.Equal(198, rendered.Height);
            Assert.True(rendered.Stride >= 153 * 4);
            Assert.Equal(rendered.Stride * rendered.Height, rendered.BgraPixels.Length);

            var hasWhitePixel = false;
            var hasDarkPixel = false;
            for (var i = 0; i < rendered.BgraPixels.Length; i += 4)
            {
                var b = rendered.BgraPixels[i];
                var g = rendered.BgraPixels[i + 1];
                var r = rendered.BgraPixels[i + 2];

                if (r == 255 && g == 255 && b == 255)
                {
                    hasWhitePixel = true;
                }
                else if (r < 64 && g < 64 && b < 64)
                {
                    hasDarkPixel = true;
                }

                if (hasWhitePixel && hasDarkPixel)
                {
                    break;
                }
            }

            Assert.True(hasWhitePixel, "Expected white background pixels in rendered page.");
            Assert.True(hasDarkPixel, "Expected dark drawn pixels in rendered page.");
        }
        finally
        {
            if (File.Exists(tempPdfPath))
            {
                File.Delete(tempPdfPath);
            }
        }
    }

    [Fact]
    public async Task SearchTextAndBookmarks_ValidPdf_ReturnsMatchesWithRectsAndOutline()
    {
        var tempPdfPath = Path.Combine(Path.GetTempPath(), $"pdfdesk_search_{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(tempPdfPath, CreateSamplePdfWithTextAndBookmark());

            using var renderer = new PdfiumRenderer();
            await renderer.OpenDocumentAsync(tempPdfPath);

            // Case-insensitive search
            var matches = await renderer.SearchTextAsync("pdfdesk", matchCase: false);
            Assert.Single(matches);
            Assert.Equal(0, matches[0].PageIndex);
            Assert.NotEmpty(matches[0].PdfRects);
            Assert.Contains("PDFDesk", matches[0].Snippet);

            // Case-sensitive mismatch
            var caseMismatch = await renderer.SearchTextAsync("pdfdesk", matchCase: true);
            Assert.Empty(caseMismatch);

            // Bookmarks / Outline
            var bookmarks = await renderer.GetBookmarksAsync();
            Assert.Single(bookmarks);
            Assert.Equal("Chapter 1", bookmarks[0].Title);
            Assert.Equal(0, bookmarks[0].PageIndex);

            // Ctrl+A full-page text selection + tight text bounding rects
            var allText = await renderer.GetAllPageTextAsync(0);
            Assert.Contains("Hello PDFDesk World", allText.Text);
            Assert.NotEmpty(allText.PdfRects);
        }
        finally
        {
            if (File.Exists(tempPdfPath))
            {
                File.Delete(tempPdfPath);
            }
        }
    }

    /// <summary>
    /// Generates a minimal, spec-compliant 1-page US Letter PDF (612x792 pt) containing:
    /// - A dark filled rectangle
    /// - Selectable text ("Hello PDFDesk World") using standard Helvetica font
    /// - A document outline bookmark ("Chapter 1") pointing to page 0
    /// </summary>
    private static byte[] CreateSamplePdfWithTextAndBookmark()
    {
        const string contentStream =
            "0.1 0.1 0.1 rg 100 300 400 120 re f\n" +
            "BT /F1 24 Tf 72 700 Td (Hello PDFDesk World) Tj ET\n";

        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Outlines 6 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(contentStream)} >>\nstream\n{contentStream}endstream\nendobj\n",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
            "6 0 obj\n<< /Type /Outlines /First 7 0 R /Last 7 0 R /Count 1 >>\nendobj\n",
            "7 0 obj\n<< /Title (Chapter 1) /Parent 6 0 R /Dest [3 0 R /Fit] >>\nendobj\n"
        };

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

        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\n");
        sb.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
