using System.Text;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class PdfAnnotationPersistenceTests
{
    [Fact]
    public async Task SaveWithAnnotationsAndOverlays_PersistsSearchableTextAndVisualContent()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p5_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var srcPath = Path.Combine(dir, "blank.pdf");
        var outPath = Path.Combine(dir, "annotated.pdf");

        try
        {
            await File.WriteAllBytesAsync(srcPath, CreateBlankOnePagePdf());

            var annotations = new List<PdfAnnotation>
            {
                new()
                {
                    Type = AnnotationTool.Highlight,
                    PdfBounds = new Rect2D(72, 650, 200, 24),
                    Color = PdfColor.Yellow
                },
                new()
                {
                    Type = AnnotationTool.Ink,
                    PdfPoints = [new Point2D(100, 500), new Point2D(150, 540), new Point2D(210, 510)],
                    PdfBounds = new Rect2D(100, 500, 110, 40),
                    Color = PdfColor.Blue,
                    StrokeWidth = 3.0
                },
                new()
                {
                    Type = AnnotationTool.Rectangle,
                    PdfBounds = new Rect2D(72, 350, 180, 90),
                    Color = PdfColor.Red,
                    StrokeWidth = 2.0
                },
                new()
                {
                    Type = AnnotationTool.TextBox,
                    PdfBounds = new Rect2D(72, 260, 240, 36),
                    Color = PdfColor.Black,
                    FontSize = 16,
                    Text = "Hello Annotation"
                },
                new()
                {
                    Type = AnnotationTool.Stamp,
                    PdfBounds = new Rect2D(320, 260, 140, 40),
                    Color = PdfColor.Green,
                    Text = "APPROVED"
                },
                new()
                {
                    Type = AnnotationTool.StickyNote,
                    PdfBounds = new Rect2D(480, 650, 24, 24),
                    Color = PdfColor.Yellow,
                    Text = "Review this section"
                }
            };

            var overlays = new DocumentOverlayOptions(
                HeaderText: "PDFDesk Header",
                FooterText: "Internal Draft",
                IncludePageNumbers: true,
                WatermarkText: "DRAFT");

            var editor = new PdfStructuralEditor();
            var plan = new List<PagePlanEntry>
            {
                new(SourcePageIndex: 0, Annotations: annotations)
            };

            await editor.SaveWithPagePlanAsync(srcPath, plan, outPath, overlayOptions: overlays);

            using var renderer = new PdfiumRenderer();
            var info = await renderer.OpenDocumentAsync(outPath);
            Assert.Equal(1, info.PageCount);

            // Verify persisted text box, stamp, header, and page number are searchable in the saved PDF
            Assert.NotEmpty(await renderer.SearchTextAsync("Hello Annotation"));
            Assert.NotEmpty(await renderer.SearchTextAsync("APPROVED"));
            Assert.NotEmpty(await renderer.SearchTextAsync("PDFDesk Header"));
            Assert.NotEmpty(await renderer.SearchTextAsync("Page 1 of 1"));

            // Verify visual pixels were rendered onto the previously blank page
            var bitmap = await renderer.RenderPageAsync(0, 306, 396);
            var nonWhitePixels = 0;
            for (var i = 0; i < bitmap.BgraPixels.Length; i += 4)
            {
                if (bitmap.BgraPixels[i] < 250 || bitmap.BgraPixels[i + 1] < 250 || bitmap.BgraPixels[i + 2] < 250)
                {
                    nonWhitePixels++;
                }
            }

            Assert.True(nonWhitePixels > 500, $"Expected >500 non-white annotated pixels, got {nonWhitePixels}.");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static byte[] CreateBlankOnePagePdf()
    {
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>\nendobj\n"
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
