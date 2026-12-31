using System.Text;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Engines.Ocr;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class ProEditingAndOcrTests
{
    [Fact]
    public void TextBlockClusterer_GroupsFragmentedRunsIntoParagraphs()
    {
        var clusterer = new TextBlockClusterer();
        var runs = new List<PdfPageObjectInfo>
        {
            // Line 1 (two runs on same baseline y=700, spanning a full wrapped prose line)
            new(0, PdfPageObjectType.Text, new Rect2D(72, 700, 120, 12), "Hello wonderful", 12),
            new(1, PdfPageObjectType.Text, new Rect2D(196, 700, 130, 12), "World of paragraphs", 12),
            // Line 2 (directly below line 1, y=684, continuation of the wrapped paragraph)
            new(2, PdfPageObjectType.Text, new Rect2D(72, 684, 140, 12), "Second line continues", 12),
            // Separate distant paragraph (y=500)
            new(3, PdfPageObjectType.Text, new Rect2D(72, 500, 100, 12), "Footer note", 12)
        };

        var blocks = clusterer.Cluster(runs);
        Assert.Equal(2, blocks.Count);
        Assert.Equal("Hello wonderful World of paragraphs Second line continues", blocks[0].Text);
        Assert.Equal([0, 1, 2], blocks[0].ObjectIndices);
        Assert.Equal("Footer note", blocks[1].Text);
        Assert.Equal([3], blocks[1].ObjectIndices);
    }

    [Fact]
    public void TextBlockClusterer_PreservesInlineBoldSpansAndDetectsUnderlinePaths()
    {
        var clusterer = new TextBlockClusterer();
        var objects = new List<PdfPageObjectInfo>
        {
            new(0, PdfPageObjectType.Text, new Rect2D(72, 700, 80, 12), "Subject:", 12, "Times New Roman", IsBold: true),
            new(1, PdfPageObjectType.Text, new Rect2D(156, 700, 140, 12), "Funding Letter", 12, "Times New Roman", IsBold: false),
            // Thin horizontal underline path right underneath both runs
            new(2, PdfPageObjectType.Path, new Rect2D(72, 698, 224, 1.0))
        };

        var blocks = clusterer.Cluster(objects);
        var block = Assert.Single(blocks);
        Assert.True(block.IsUnderline);
        Assert.Contains(2, block.ObjectIndices);
        Assert.NotNull(block.Spans);
        Assert.Equal(2, block.Spans!.Count);
        Assert.True(block.Spans[0].IsBold);
        Assert.True(block.Spans[0].IsUnderline);
        Assert.False(block.Spans[1].IsBold);
        Assert.True(block.Spans[1].IsUnderline);
    }

    [Fact]
    public void TesseractTsvParser_ExtractsWordsAndBoundingBoxes()
    {
        const string sampleTsv =
            "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
            "5\t1\t1\t1\t1\t1\t100\t200\t80\t24\t96.5\tInvoice\n" +
            "5\t1\t1\t1\t1\t2\t190\t200\t60\t24\t94.0\t2026\n";

        var result = TesseractOcrEngine.ParseTsvOutput(sampleTsv, 1000, 1400);
        Assert.Equal("Invoice 2026", result.FullText);
        Assert.Equal(2, result.Words.Count);
        Assert.Equal("Invoice", result.Words[0].Text);
        Assert.Equal(100, result.Words[0].PixelBounds.X);
        Assert.Equal(200, result.Words[0].PixelBounds.Y);
    }

    [Fact]
    public async Task DirectObjectEditing_ReplacesExistingPdfTextInPlace()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p7_edit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var srcPath = Path.Combine(dir, "original.pdf");
        var outPath = Path.Combine(dir, "edited.pdf");

        try
        {
            await File.WriteAllBytesAsync(srcPath, CreatePdfWithText("Original Typo Here"));

            IReadOnlyList<PdfPageObjectInfo> objects;
            using (var renderer = new PdfiumRenderer())
            {
                await renderer.OpenDocumentAsync(srcPath);
                objects = await renderer.GetPageObjectsAsync(0);
            }

            var textObj = Assert.Single(objects, o => o.ObjectType == PdfPageObjectType.Text);
            Assert.Contains("Original Typo Here", textObj.Text);

            var edit = new PageObjectEdit
            {
                ObjectIndices = [textObj.ObjectIndex],
                ObjectType = PdfPageObjectType.Text,
                OriginalPdfBounds = textObj.PdfBounds,
                ReplacementText = "Corrected Text Here",
                FontSize = textObj.FontSize
            };

            var editor = new PdfStructuralEditor();
            await editor.SaveWithPagePlanAsync(
                srcPath,
                [new PagePlanEntry(0, ObjectEdits: [edit])],
                outPath);

            using (var verify = new PdfiumRenderer())
            {
                await verify.OpenDocumentAsync(outPath);
                Assert.NotEmpty(await verify.SearchTextAsync("Corrected Text Here"));
                Assert.Empty(await verify.SearchTextAsync("Original Typo Here"));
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
    public async Task TesseractOcr_EmbedsInvisibleSearchableTextLayerIntoPdf()
    {
        var ocrEngine = new TesseractOcrEngine();
        if (!ocrEngine.IsAvailable)
        {
            return; // Skip gracefully on CI environments without tesseract installed
        }

        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p7_ocr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var textSourcePdf = Path.Combine(dir, "render_source.pdf");
        var blankScanPdf = Path.Combine(dir, "blank_target.pdf");
        var searchablePdf = Path.Combine(dir, "searchable.pdf");

        try
        {
            await File.WriteAllBytesAsync(textSourcePdf, CreatePdfWithText("PDFDESK OCR TEST"));
            await File.WriteAllBytesAsync(blankScanPdf, CreatePdfWithText(string.Empty));

            RenderedPageBitmap scannedImage;
            using (var renderer = new PdfiumRenderer())
            {
                await renderer.OpenDocumentAsync(textSourcePdf);
                scannedImage = await renderer.RenderPageAsync(0, 1224, 1584);
            }

            var ocrResult = await ocrEngine.RecognizePageWithBoxesAsync(scannedImage, "eng");
            Assert.NotEmpty(ocrResult.Words);
            Assert.Contains("OCR", ocrResult.FullText, StringComparison.OrdinalIgnoreCase);

            // Embed OCR invisible text layer into the previously empty PDF
            var editor = new PdfStructuralEditor();
            await editor.SaveWithPagePlanAsync(
                blankScanPdf,
                [new PagePlanEntry(0, OcrOverlay: ocrResult)],
                searchablePdf);

            using (var verify = new PdfiumRenderer())
            {
                await verify.OpenDocumentAsync(searchablePdf);
                var matches = await verify.SearchTextAsync("OCR", matchCase: false);
                Assert.NotEmpty(matches);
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

    private static byte[] CreatePdfWithText(string text)
    {
        var contentStream = string.IsNullOrEmpty(text)
            ? "\n"
            : $"BT /F1 32 Tf 72 680 Td ({text}) Tj ET\n";

        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(contentStream)} >>\nstream\n{contentStream}endstream\nendobj\n",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n"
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
