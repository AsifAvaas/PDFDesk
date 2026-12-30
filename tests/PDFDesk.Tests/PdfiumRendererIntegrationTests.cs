using System.Text;
using PDFDesk.Core.Models;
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
            await File.WriteAllBytesAsync(tempPdfPath, CreateMinimalSamplePdf());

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

            // Verify the page contains both white background pixels and non-white drawn rectangle pixels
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
            Assert.True(hasDarkPixel, "Expected dark drawn rectangle pixels in rendered page.");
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
    /// Generates a minimal, spec-compliant 1-page US Letter PDF (612x792 pt) containing a dark filled rectangle.
    /// </summary>
    private static byte[] CreateMinimalSamplePdf()
    {
        const string contentStream = "0.1 0.1 0.1 rg 100 300 400 200 re f\n";
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(contentStream)} >>\nstream\n{contentStream}endstream\nendobj\n"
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
