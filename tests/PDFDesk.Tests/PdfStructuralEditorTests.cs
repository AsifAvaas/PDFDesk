using System.Text;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class PdfStructuralEditorTests
{
    [Fact]
    public async Task SaveWithPagePlan_ReorderRotateAndInsertBlank_RoundTripsAccurately()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p4_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var srcPath = Path.Combine(dir, "source.pdf");
        var outPath = Path.Combine(dir, "saved.pdf");

        try
        {
            await File.WriteAllBytesAsync(srcPath, CreateTwoPagePdf());

            var editor = new PdfStructuralEditor();
            var plan = new List<PagePlanEntry>
            {
                new(SourcePageIndex: 1, AddedRotation: PageRotation.Rotate90),
                new(SourcePageIndex: null, BlankWidthPoints: 500, BlankHeightPoints: 700),
                new(SourcePageIndex: 0, AddedRotation: PageRotation.Rotate0)
            };

            await editor.SaveWithPagePlanAsync(srcPath, plan, outPath);

            using var renderer = new PdfiumRenderer();
            var info = await renderer.OpenDocumentAsync(outPath);

            Assert.Equal(3, info.PageCount);

            // Page 0: originally 612x792 rotated 90° -> 792x612
            var p0 = renderer.GetPageSize(0);
            Assert.Equal(792, p0.WidthPoints, 1e-2);
            Assert.Equal(612, p0.HeightPoints, 1e-2);

            // Page 1: inserted blank 500x700
            var p1 = renderer.GetPageSize(1);
            Assert.Equal(500, p1.WidthPoints, 1e-2);
            Assert.Equal(700, p1.HeightPoints, 1e-2);

            // Page 2: original page 0 (612x792)
            var p2 = renderer.GetPageSize(2);
            Assert.Equal(612, p2.WidthPoints, 1e-2);
            Assert.Equal(792, p2.HeightPoints, 1e-2);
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
    public async Task MergeAndSplit_RoundTripsExpectedPageCounts()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_ms_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var pdfA = Path.Combine(dir, "a.pdf");
        var pdfB = Path.Combine(dir, "b.pdf");
        var merged = Path.Combine(dir, "merged.pdf");
        var split = Path.Combine(dir, "split.pdf");

        try
        {
            await File.WriteAllBytesAsync(pdfA, CreateTwoPagePdf());
            await File.WriteAllBytesAsync(pdfB, CreateTwoPagePdf());

            var editor = new PdfStructuralEditor();
            await editor.MergeAsync([pdfA, pdfB], merged);

            using (var renderer = new PdfiumRenderer())
            {
                var mergedInfo = await renderer.OpenDocumentAsync(merged);
                Assert.Equal(4, mergedInfo.PageCount);
            }

            await editor.SplitAsync(merged, [0, 3], split);

            using (var renderer = new PdfiumRenderer())
            {
                var splitInfo = await renderer.OpenDocumentAsync(split);
                Assert.Equal(2, splitInfo.PageCount);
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

    private static byte[] CreateTwoPagePdf()
    {
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>\nendobj\n",
            "4 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>\nendobj\n"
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
