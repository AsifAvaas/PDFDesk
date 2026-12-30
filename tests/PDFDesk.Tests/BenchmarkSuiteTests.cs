using System.Diagnostics;
using System.Text;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

/// <summary>
/// Phase 8 50-PDF diverse benchmark suite verifying zero crashes, fast initial page render (&lt;200ms),
/// and bounded memory (&lt;300MB) across varied document shapes.
/// </summary>
public sealed class BenchmarkSuiteTests
{
    [Fact]
    public async Task FiftyDiversePdfs_RenderAndSearchWithZeroCrashesAndWithinNfrBudgets()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_bench50_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);

        try
        {
            var renderTimesMs = new List<double>(50);

            for (var i = 0; i < 50; i++)
            {
                var pdfPath = Path.Combine(dir, $"bench_{i:D2}.pdf");
                var pageCount = (i % 5) + 1;
                var width = (i % 3 == 0) ? 792 : 612;  // mix landscape & portrait
                var height = (i % 3 == 0) ? 612 : 792;
                var vectorRects = (i % 4 == 0) ? 40 : 4; // mix vector-heavy & light docs

                await File.WriteAllBytesAsync(pdfPath, GenerateSyntheticPdf(i, pageCount, width, height, vectorRects));

                using var renderer = new PdfiumRenderer();
                var sw = Stopwatch.StartNew();

                var info = await renderer.OpenDocumentAsync(pdfPath);
                Assert.Equal(pageCount, info.PageCount);

                var size = renderer.GetPageSize(0);
                Assert.Equal(width, size.WidthPoints, 1e-2);
                Assert.Equal(height, size.HeightPoints, 1e-2);

                var bmp = await renderer.RenderPageAsync(0, 306, 396);
                sw.Stop();
                renderTimesMs.Add(sw.Elapsed.TotalMilliseconds);

                Assert.Equal(306, bmp.Width);
                Assert.Equal(396, bmp.Height);

                var matches = await renderer.SearchTextAsync($"DOC_{i:D2}");
                Assert.NotEmpty(matches);
            }

            // NFR Verification: average initial open+render well under 200ms and managed memory under 300MB
            var avgRenderMs = renderTimesMs.Average();
            Assert.True(avgRenderMs < 200.0, $"Expected average open+render < 200ms, got {avgRenderMs:F1}ms.");

            var managedMemoryMb = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);
            Assert.True(managedMemoryMb < 300.0, $"Expected managed memory < 300MB, got {managedMemoryMb:F1}MB.");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static byte[] GenerateSyntheticPdf(int docId, int pageCount, int width, int height, int vectorRectCount)
    {
        var objects = new List<string>();
        var pageRefs = new List<string>();

        // 1 = Catalog, 2 = Pages, 3 = Font
        objects.Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        objects.Add(string.Empty); // placeholder for object 2 (Pages)
        objects.Add("3 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");

        var nextObjId = 4;
        for (var p = 0; p < pageCount; p++)
        {
            var pageObjId = nextObjId++;
            var contentObjId = nextObjId++;
            pageRefs.Add($"{pageObjId} 0 R");

            var contentSb = new StringBuilder();
            for (var v = 0; v < vectorRectCount; v++)
            {
                var x = 20 + (v * 11) % Math.Max(40, width - 60);
                var y = 20 + (v * 17) % Math.Max(40, height - 60);
                contentSb.Append($"0.85 0.88 0.95 rg {x} {y} 24 14 re f\n");
            }
            contentSb.Append($"0 0 0 rg BT /F1 14 Tf 48 {height - 64} Td (Benchmark DOC_{docId:D2} Page {p + 1}) Tj ET\n");
            var streamStr = contentSb.ToString();

            objects.Add($"{pageObjId} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentObjId} 0 R >>\nendobj\n");
            objects.Add($"{contentObjId} 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(streamStr)} >>\nstream\n{streamStr}endstream\nendobj\n");
        }

        objects[1] = $"2 0 obj\n<< /Type /Pages /Kids [{string.Join(" ", pageRefs)}] /Count {pageCount} >>\nendobj\n";

        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(obj);
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\n");
        sb.Append($"startxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
