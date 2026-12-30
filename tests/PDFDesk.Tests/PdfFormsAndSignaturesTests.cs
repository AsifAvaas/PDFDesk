using System.Text;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Tests;

public sealed class PdfFormsAndSignaturesTests
{
    [Fact]
    public async Task AcroFormDetectionAndFlattenSave_RoundTripsFilledFields()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdfdesk_p6_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var formPdfPath = Path.Combine(dir, "acroform.pdf");
        var savedPdfPath = Path.Combine(dir, "filled_flattened.pdf");

        try
        {
            await File.WriteAllBytesAsync(formPdfPath, CreateSampleAcroFormPdf());

            IReadOnlyList<PdfFormField> detectedFields;
            using (var renderer = new PdfiumRenderer())
            {
                var info = await renderer.OpenDocumentAsync(formPdfPath);
                Assert.Equal(1, info.PageCount);

                detectedFields = await renderer.GetFormFieldsAsync(0);
                Assert.Equal(2, detectedFields.Count);

                var textField = Assert.Single(detectedFields, f => f.FieldType == PdfFormFieldType.TextField);
                Assert.Equal("FullName", textField.Name);

                var checkBox = Assert.Single(detectedFields, f => f.FieldType == PdfFormFieldType.CheckBox);
                Assert.Equal("AcceptTerms", checkBox.Name);

                // Fill out the form fields
                textField.Value = "Jane Doe";
                checkBox.IsChecked = true;
            }

            // Save with FlattenForms = true
            var editor = new PdfStructuralEditor();
            var plan = new List<PagePlanEntry>
            {
                new(SourcePageIndex: 0, FormFields: detectedFields, FlattenForms: true)
            };
            await editor.SaveWithPagePlanAsync(formPdfPath, plan, savedPdfPath);

            // Reopen and verify filled text is searchable & interactive widgets were flattened
            using (var verifyRenderer = new PdfiumRenderer())
            {
                await verifyRenderer.OpenDocumentAsync(savedPdfPath);

                var matches = await verifyRenderer.SearchTextAsync("Jane Doe");
                Assert.NotEmpty(matches);

                var remainingFields = await verifyRenderer.GetFormFieldsAsync(0);
                Assert.Empty(remainingFields);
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

    /// <summary>
    /// Generates a spec-compliant 1-page PDF with an AcroForm containing a TextField ("FullName")
    /// and a CheckBox ("AcceptTerms").
    /// </summary>
    private static byte[] CreateSampleAcroFormPdf()
    {
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R] /NeedAppearances true >> >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R 5 0 R] >>\nendobj\n",
            "4 0 obj\n<< /Type /Annot /Subtype /Widget /FT /Tx /T (FullName) /Rect [72 680 300 704] /P 3 0 R /DA (/Helv 12 Tf 0 g) >>\nendobj\n",
            "5 0 obj\n<< /Type /Annot /Subtype /Widget /FT /Btn /T (AcceptTerms) /Rect [72 640 90 658] /P 3 0 R /V /Off /AS /Off >>\nendobj\n"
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
