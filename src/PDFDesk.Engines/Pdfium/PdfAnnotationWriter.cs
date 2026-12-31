using System.Runtime.InteropServices;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFiumCore;

namespace PDFDesk.Engines.Pdfium;

/// <summary>
/// Persists <see cref="PdfAnnotation"/> items and <see cref="DocumentOverlayOptions"/>
/// (headers, footers, page numbers, watermarks) directly into PDFium pages before saving.
/// Must be called while holding <see cref="PdfiumEngineInitializer.NativeLock"/>.
/// </summary>
internal static class PdfAnnotationWriter
{
    private const int AnnotSubtypeText = 1; // PDF /Text sticky note annotation
    private const int FillModeNone = 0;
    private const int FillModeWinding = 2;

    public static void ApplyAnnotationsAndOverlaysUnsafe(
        FpdfDocumentT doc,
        FpdfPageT page,
        int pageNumberOneBased,
        int totalPages,
        IReadOnlyList<PdfAnnotation>? annotations,
        DocumentOverlayOptions? overlayOptions,
        IReadOnlyList<PdfFormField>? formFields = null,
        bool flattenForms = false,
        IReadOnlyList<PageObjectEdit>? objectEdits = null,
        OcrPageResult? ocrOverlay = null)
    {
        var modified = false;

        if (objectEdits is { Count: > 0 })
        {
            ApplyPageObjectEditsUnsafe(doc, page, objectEdits);
            modified = true;
        }

        if (ocrOverlay is { Words.Count: > 0 })
        {
            ApplyOcrTextLayerUnsafe(doc, page, ocrOverlay);
            modified = true;
        }

        if (annotations is { Count: > 0 })
        {
            var redactions = annotations.Where(a => a.Type == AnnotationTool.Redaction).ToList();
            if (redactions.Count > 0)
            {
                ApplyTrueRedactionsUnsafe(page, redactions);
                modified = true;
            }

            foreach (var annotation in annotations.Where(a => a.Type != AnnotationTool.Redaction))
            {
                WriteAnnotationUnsafe(doc, page, annotation);
                modified = true;
            }
        }

        if (formFields is { Count: > 0 })
        {
            WriteFormFieldsUnsafe(doc, page, formFields, flattenForms);
            modified = true;
        }

        if (overlayOptions is { HasAnyOverlay: true })
        {
            WriteDocumentOverlaysUnsafe(doc, page, pageNumberOneBased, totalPages, overlayOptions);
            modified = true;
        }

        if (modified)
        {
            fpdf_edit.FPDFPageGenerateContent(page);
        }
    }

    private static void ApplyTrueRedactionsUnsafe(FpdfPageT page, List<PdfAnnotation> redactions)
    {
        // Step 1: Permanently remove all underlying PDF objects (text, images, vectors) intersecting any redaction zone
        var toRemove = new List<FpdfPageobjectT>();
        var objCount = fpdf_edit.FPDFPageCountObjects(page);

        for (var i = 0; i < objCount; i++)
        {
            var obj = fpdf_edit.FPDFPageGetObject(page, i);
            if (obj is null || obj.__Instance == IntPtr.Zero)
            {
                continue;
            }

            float left = 0, bottom = 0, right = 0, top = 0;
            if (fpdf_edit.FPDFPageObjGetBounds(obj, ref left, ref bottom, ref right, ref top) == 0)
            {
                continue;
            }

            var objRect = new Rect2D(left, bottom, Math.Max(0, right - left), Math.Max(0, top - bottom));
            if (redactions.Any(r => RectsIntersect(objRect, r.PdfBounds)))
            {
                toRemove.Add(obj);
            }
        }

        foreach (var obj in toRemove)
        {
            fpdf_edit.FPDFPageRemoveObject(page, obj);
        }

        // Step 2: Paint solid opaque black redaction bars over the cleared regions
        foreach (var redaction in redactions)
        {
            var bar = fpdf_edit.FPDFPageObjCreateNewRect(
                (float)redaction.PdfBounds.X,
                (float)redaction.PdfBounds.Y,
                (float)Math.Max(2, redaction.PdfBounds.Width),
                (float)Math.Max(2, redaction.PdfBounds.Height));
            if (bar is not null && bar.__Instance != IntPtr.Zero)
            {
                fpdf_edit.FPDFPageObjSetFillColor(bar, 0, 0, 0, 255);
                fpdf_edit.FPDFPathSetDrawMode(bar, FillModeWinding, stroke: 0);
                fpdf_edit.FPDFPageInsertObject(page, bar);
            }
        }
    }

    private static bool RectsIntersect(Rect2D a, Rect2D b) =>
        a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    private static void ApplyPageObjectEditsUnsafe(
        FpdfDocumentT doc,
        FpdfPageT page,
        IReadOnlyList<PageObjectEdit> edits)
    {
        var objectsToRemove = new List<FpdfPageobjectT>();
        var totalObjects = fpdf_edit.FPDFPageCountObjects(page);

        foreach (var edit in edits)
        {
            var isTextReplacement = edit.ReplacementText is not null;

            if (edit.IsDeleted || isTextReplacement)
            {
                foreach (var idx in edit.ObjectIndices)
                {
                    if (idx >= 0 && idx < totalObjects)
                    {
                        var obj = fpdf_edit.FPDFPageGetObject(page, idx);
                        if (obj is not null && obj.__Instance != IntPtr.Zero)
                        {
                            objectsToRemove.Add(obj);
                        }
                    }
                }
            }
            else
            {
                // Direct move / scale / rotate on existing PDF objects
                var cx = edit.OriginalPdfBounds.X + edit.OriginalPdfBounds.Width * 0.5;
                var cy = edit.OriginalPdfBounds.Y + edit.OriginalPdfBounds.Height * 0.5;
                var rad = -edit.RotationDegrees * Math.PI / 180.0;
                var cos = Math.Cos(rad);
                var sin = Math.Sin(rad);
                var sx = Math.Clamp(edit.ScaleX, 0.1, 10.0);
                var sy = Math.Clamp(edit.ScaleY, 0.1, 10.0);

                // Affine transform: translate(-cx, -cy) -> scale -> rotate -> translate(cx + dx, cy + dy)
                var a = sx * cos;
                var b = sx * sin;
                var c = -sy * sin;
                var d = sy * cos;
                var e = (cx + edit.DeltaX) - (a * cx + c * cy);
                var f = (cy + edit.DeltaY) - (b * cx + d * cy);

                foreach (var idx in edit.ObjectIndices)
                {
                    if (idx >= 0 && idx < totalObjects)
                    {
                        var obj = fpdf_edit.FPDFPageGetObject(page, idx);
                        if (obj is not null && obj.__Instance != IntPtr.Zero)
                        {
                            fpdf_edit.FPDFPageObjTransform(obj, a, b, c, d, e, f);
                        }
                    }
                }
            }
        }

        // Remove deleted or replaced native objects cleanly
        foreach (var obj in objectsToRemove)
        {
            fpdf_edit.FPDFPageRemoveObject(page, obj);
        }

        // Insert replacement text blocks using metric-compatible standard Helvetica font fallback
        foreach (var edit in edits.Where(e => !e.IsDeleted && e.ReplacementText is not null))
        {
            var bounds = edit.OriginalPdfBounds;
            var targetX = bounds.X + edit.DeltaX;
            var targetY = bounds.Y + edit.DeltaY;

            if (edit.MaskOriginalBackground)
            {
                var mask = fpdf_edit.FPDFPageObjCreateNewRect(
                    (float)(bounds.X - 2),
                    (float)(bounds.Y - 2),
                    (float)(bounds.Width + 4),
                    (float)(bounds.Height + 4));
                if (mask is not null && mask.__Instance != IntPtr.Zero)
                {
                    fpdf_edit.FPDFPageObjSetFillColor(mask, 255, 255, 255, 255);
                    fpdf_edit.FPDFPathSetDrawMode(mask, FillModeWinding, stroke: 0);
                    fpdf_edit.FPDFPageInsertObject(page, mask);
                }
            }

            var fontSize = (float)Math.Clamp(edit.FontSize, 6, 96);
            var wrappedLines = TextBlockClusterer.WrapText(edit.ReplacementText!, bounds.Width, fontSize);
            var topY = targetY + Math.Max(fontSize, bounds.Height) - fontSize;

            for (var i = 0; i < wrappedLines.Count; i++)
            {
                if (string.IsNullOrEmpty(wrappedLines[i]))
                {
                    continue;
                }

                InsertTextObjectUnsafe(
                    doc,
                    page,
                    wrappedLines[i],
                    fontSize,
                    targetX,
                    topY - i * (fontSize * 1.25),
                    20, 20, 20, 255);
            }
        }
    }

    private static void ApplyOcrTextLayerUnsafe(FpdfDocumentT doc, FpdfPageT page, OcrPageResult ocr)
    {
        if (ocr.ImageWidth <= 0 || ocr.ImageHeight <= 0)
        {
            return;
        }

        var pageWidth = fpdfview.FPDF_GetPageWidth(page);
        var pageHeight = fpdfview.FPDF_GetPageHeight(page);
        var scaleX = pageWidth / ocr.ImageWidth;
        var scaleY = pageHeight / ocr.ImageHeight;

        foreach (var word in ocr.Words)
        {
            if (string.IsNullOrWhiteSpace(word.Text))
            {
                continue;
            }

            var pdfX = word.PixelBounds.X * scaleX;
            var pdfH = Math.Max(6.0, word.PixelBounds.Height * scaleY);
            var pdfY = pageHeight - ((word.PixelBounds.Y + word.PixelBounds.Height) * scaleY);

            var textObj = fpdf_edit.FPDFPageObjNewTextObj(doc, "Helvetica", (float)Math.Clamp(pdfH * 0.9, 6, 72));
            if (textObj is null || textObj.__Instance == IntPtr.Zero)
            {
                continue;
            }

            var utf16 = ToNullTerminatedUtf16(word.Text);
            fpdf_edit.FPDFTextSetText(textObj, ref utf16[0]);
            fpdf_edit.FPDFTextObjSetTextRenderMode(textObj, FPDF_TEXT_RENDERMODE.FPDF_TEXTRENDERMODE_INVISIBLE);
            fpdf_edit.FPDFPageObjTransform(textObj, 1, 0, 0, 1, pdfX, pdfY);
            fpdf_edit.FPDFPageInsertObject(page, textObj);
        }
    }

    private static void WriteFormFieldsUnsafe(
        FpdfDocumentT doc,
        FpdfPageT page,
        IReadOnlyList<PdfFormField> formFields,
        bool flattenForms)
    {
        foreach (var field in formFields)
        {
            // Persist value into underlying PDF widget annotation when not flattening
            if (!flattenForms)
            {
                var annot = fpdf_annot.FPDFPageGetAnnot(page, field.AnnotIndex);
                if (annot is not null && annot.__Instance != IntPtr.Zero)
                {
                    try
                    {
                        if (field.FieldType is PdfFormFieldType.TextField or PdfFormFieldType.ComboBox or PdfFormFieldType.ListBox &&
                            !string.IsNullOrEmpty(field.Value))
                        {
                            var utf16 = ToNullTerminatedUtf16(field.Value);
                            fpdf_annot.FPDFAnnotSetStringValue(annot, "V", ref utf16[0]);
                        }
                    }
                    finally
                    {
                        fpdf_annot.FPDFPageCloseAnnot(annot);
                    }
                }
            }

            // Render crisp filled field appearance onto the page so values display consistently in all viewers
            if (field.FieldType is PdfFormFieldType.TextField or PdfFormFieldType.ComboBox or PdfFormFieldType.ListBox)
            {
                if (!string.IsNullOrWhiteSpace(field.Value))
                {
                    var fontSize = (float)Math.Clamp(field.PdfBounds.Height * 0.62, 8, 14);
                    var lines = field.Value.Replace("\r\n", "\n").Split('\n');
                    var topY = field.PdfBounds.Y + field.PdfBounds.Height - fontSize - 2;
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (string.IsNullOrEmpty(lines[i]))
                        {
                            continue;
                        }

                        InsertTextObjectUnsafe(
                            doc,
                            page,
                            lines[i],
                            fontSize,
                            field.PdfBounds.X + 3,
                            topY - i * (fontSize * 1.2),
                            20, 20, 30, 255);
                    }
                }
            }
            else if (field.FieldType is PdfFormFieldType.CheckBox or PdfFormFieldType.RadioButton && field.IsChecked)
            {
                var b = field.PdfBounds;
                var pad = Math.Max(2.0, Math.Min(b.Width, b.Height) * 0.2);
                InsertLinePathUnsafe(
                    page,
                    (float)(b.X + pad), (float)(b.Y + pad),
                    (float)(b.Right - pad), (float)(b.Bottom - pad),
                    20, 20, 30, 255, 1.8f);
                InsertLinePathUnsafe(
                    page,
                    (float)(b.X + pad), (float)(b.Bottom - pad),
                    (float)(b.Right - pad), (float)(b.Y + pad),
                    20, 20, 30, 255, 1.8f);
            }
        }

        if (flattenForms)
        {
            // Remove widget annotations in reverse index order to permanently flatten the form
            var widgetIndices = formFields
                .Select(f => f.AnnotIndex)
                .Distinct()
                .OrderByDescending(i => i)
                .ToList();

            foreach (var idx in widgetIndices)
            {
                fpdf_annot.FPDFPageRemoveAnnot(page, idx);
            }
        }
    }

    private static void WriteAnnotationUnsafe(FpdfDocumentT doc, FpdfPageT page, PdfAnnotation annot)
    {
        var alpha = (uint)Math.Clamp((int)Math.Round(annot.Color.A * annot.Opacity), 0, 255);
        var r = (uint)annot.Color.R;
        var g = (uint)annot.Color.G;
        var b = (uint)annot.Color.B;
        var strokeW = (float)Math.Max(0.5, annot.StrokeWidth);

        switch (annot.Type)
        {
            case AnnotationTool.Highlight:
            {
                var highlightAlpha = (uint)Math.Clamp((int)Math.Round(alpha * 0.40), 20, 140);
                var rects = annot.PdfQuadRects.Count > 0 ? annot.PdfQuadRects : [annot.PdfBounds];
                foreach (var rBox in rects)
                {
                    var rect = fpdf_edit.FPDFPageObjCreateNewRect(
                        (float)rBox.X,
                        (float)rBox.Y,
                        (float)Math.Max(1, rBox.Width),
                        (float)Math.Max(1, rBox.Height));
                    if (rect is not null && rect.__Instance != IntPtr.Zero)
                    {
                        fpdf_edit.FPDFPageObjSetFillColor(rect, r, g, b, highlightAlpha);
                        fpdf_edit.FPDFPathSetDrawMode(rect, FillModeWinding, stroke: 0);
                        fpdf_edit.FPDFPageInsertObject(page, rect);
                    }
                }
                break;
            }

            case AnnotationTool.Underline:
            {
                var rects = annot.PdfQuadRects.Count > 0 ? annot.PdfQuadRects : [annot.PdfBounds];
                foreach (var rBox in rects)
                {
                    var y = (float)rBox.Y;
                    InsertLinePathUnsafe(page, (float)rBox.X, y, (float)rBox.Right, y, r, g, b, alpha, strokeW);
                }
                break;
            }

            case AnnotationTool.Strikethrough:
            {
                var rects = annot.PdfQuadRects.Count > 0 ? annot.PdfQuadRects : [annot.PdfBounds];
                foreach (var rBox in rects)
                {
                    var y = (float)(rBox.Y + rBox.Height * 0.5);
                    InsertLinePathUnsafe(page, (float)rBox.X, y, (float)rBox.Right, y, r, g, b, alpha, strokeW);
                }
                break;
            }

            case AnnotationTool.Ink:
            {
                if (annot.PdfPoints.Count < 2)
                {
                    break;
                }

                var path = fpdf_edit.FPDFPageObjCreateNewPath((float)annot.PdfPoints[0].X, (float)annot.PdfPoints[0].Y);
                if (path is null || path.__Instance == IntPtr.Zero)
                {
                    break;
                }

                for (var i = 1; i < annot.PdfPoints.Count; i++)
                {
                    fpdf_edit.FPDFPathLineTo(path, (float)annot.PdfPoints[i].X, (float)annot.PdfPoints[i].Y);
                }

                fpdf_edit.FPDFPageObjSetStrokeColor(path, r, g, b, alpha);
                fpdf_edit.FPDFPageObjSetStrokeWidth(path, strokeW);
                fpdf_edit.FPDFPathSetDrawMode(path, FillModeNone, stroke: 1);
                fpdf_edit.FPDFPageInsertObject(page, path);
                break;
            }

            case AnnotationTool.Rectangle:
            {
                var rect = fpdf_edit.FPDFPageObjCreateNewRect(
                    (float)annot.PdfBounds.X,
                    (float)annot.PdfBounds.Y,
                    (float)Math.Max(1, annot.PdfBounds.Width),
                    (float)Math.Max(1, annot.PdfBounds.Height));
                if (rect is not null && rect.__Instance != IntPtr.Zero)
                {
                    fpdf_edit.FPDFPageObjSetStrokeColor(rect, r, g, b, alpha);
                    fpdf_edit.FPDFPageObjSetStrokeWidth(rect, strokeW);
                    fpdf_edit.FPDFPathSetDrawMode(rect, FillModeNone, stroke: 1);
                    fpdf_edit.FPDFPageInsertObject(page, rect);
                }
                break;
            }

            case AnnotationTool.Ellipse:
            {
                InsertEllipsePathUnsafe(page, annot.PdfBounds, r, g, b, alpha, strokeW);
                break;
            }

            case AnnotationTool.Line:
            case AnnotationTool.Arrow:
            {
                var p0 = annot.PdfPoints.Count >= 2 ? annot.PdfPoints[0] : new Point2D(annot.PdfBounds.X, annot.PdfBounds.Y);
                var p1 = annot.PdfPoints.Count >= 2 ? annot.PdfPoints[^1] : new Point2D(annot.PdfBounds.Right, annot.PdfBounds.Bottom);

                InsertLinePathUnsafe(page, (float)p0.X, (float)p0.Y, (float)p1.X, (float)p1.Y, r, g, b, alpha, strokeW);

                if (annot.Type == AnnotationTool.Arrow)
                {
                    var angle = Math.Atan2(p1.Y - p0.Y, p1.X - p0.X);
                    var headLen = Math.Max(10.0, strokeW * 4.0);
                    var spread = Math.PI / 6.0;

                    var leftX = (float)(p1.X - headLen * Math.Cos(angle - spread));
                    var leftY = (float)(p1.Y - headLen * Math.Sin(angle - spread));
                    var rightX = (float)(p1.X - headLen * Math.Cos(angle + spread));
                    var rightY = (float)(p1.Y - headLen * Math.Sin(angle + spread));

                    InsertLinePathUnsafe(page, (float)p1.X, (float)p1.Y, leftX, leftY, r, g, b, alpha, strokeW);
                    InsertLinePathUnsafe(page, (float)p1.X, (float)p1.Y, rightX, rightY, r, g, b, alpha, strokeW);
                }
                break;
            }

            case AnnotationTool.StickyNote:
            {
                // Persist as a standard PDF /Text annotation so Chrome/Adobe Reader display the comment
                var pdfAnnot = fpdf_annot.FPDFPageCreateAnnot(page, AnnotSubtypeText);
                if (pdfAnnot is not null && pdfAnnot.__Instance != IntPtr.Zero)
                {
                    try
                    {
                        var rect = new FS_RECTF_
                        {
                            Left = (float)annot.PdfBounds.X,
                            Bottom = (float)annot.PdfBounds.Y,
                            Right = (float)(annot.PdfBounds.X + Math.Max(20, annot.PdfBounds.Width)),
                            Top = (float)(annot.PdfBounds.Y + Math.Max(20, annot.PdfBounds.Height))
                        };
                        fpdf_annot.FPDFAnnotSetRect(pdfAnnot, rect);
                        fpdf_annot.FPDFAnnotSetColor(pdfAnnot, FPDFANNOT_COLORTYPE.FPDFANNOT_COLORTYPE_Color, r, g, b, alpha);

                        if (!string.IsNullOrEmpty(annot.Text))
                        {
                            var utf16 = ToNullTerminatedUtf16(annot.Text);
                            fpdf_annot.FPDFAnnotSetStringValue(pdfAnnot, "Contents", ref utf16[0]);
                        }
                    }
                    finally
                    {
                        fpdf_annot.FPDFPageCloseAnnot(pdfAnnot);
                    }
                }
                break;
            }

            case AnnotationTool.TextBox:
            {
                if (!string.IsNullOrWhiteSpace(annot.Text))
                {
                    var fontSize = (float)Math.Clamp(annot.FontSize, 6, 96);
                    var fontName = (annot.IsBold, annot.IsItalic) switch
                    {
                        (true, true) => "Helvetica-BoldOblique",
                        (true, false) => "Helvetica-Bold",
                        (false, true) => "Helvetica-Oblique",
                        _ => "Helvetica"
                    };

                    var lines = annot.Text.Replace("\r\n", "\n").Split('\n');
                    var startY = annot.PdfBounds.Y + Math.Max(fontSize, annot.PdfBounds.Height) - fontSize;

                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (string.IsNullOrEmpty(lines[i]))
                        {
                            continue;
                        }

                        var lineY = startY - i * (fontSize * 1.25);
                        InsertTextObjectUnsafe(
                            doc,
                            page,
                            lines[i],
                            fontSize,
                            annot.PdfBounds.X,
                            lineY,
                            r, g, b, alpha,
                            fontName);

                        if (annot.IsUnderline)
                        {
                            var estWidth = Math.Max(12.0, lines[i].Length * fontSize * 0.52);
                            InsertLinePathUnsafe(
                                page,
                                (float)annot.PdfBounds.X,
                                (float)(lineY - 2),
                                (float)(annot.PdfBounds.X + estWidth),
                                (float)(lineY - 2),
                                r, g, b, alpha,
                                Math.Max(0.8f, fontSize * 0.07f));
                        }
                    }
                }
                break;
            }

            case AnnotationTool.Stamp:
            {
                var label = string.IsNullOrWhiteSpace(annot.Text) ? "APPROVED" : annot.Text.Trim().ToUpperInvariant();
                var w = Math.Max(80, annot.PdfBounds.Width);
                var h = Math.Max(28, annot.PdfBounds.Height);
                var rect = fpdf_edit.FPDFPageObjCreateNewRect((float)annot.PdfBounds.X, (float)annot.PdfBounds.Y, (float)w, (float)h);
                if (rect is not null && rect.__Instance != IntPtr.Zero)
                {
                    fpdf_edit.FPDFPageObjSetStrokeColor(rect, r, g, b, alpha);
                    fpdf_edit.FPDFPageObjSetStrokeWidth(rect, 2.5f);
                    fpdf_edit.FPDFPathSetDrawMode(rect, FillModeNone, stroke: 1);
                    fpdf_edit.FPDFPageInsertObject(page, rect);
                }

                var stampFontSize = (float)Math.Clamp(h * 0.55, 10, 36);
                InsertTextObjectUnsafe(
                    doc,
                    page,
                    label,
                    stampFontSize,
                    annot.PdfBounds.X + 8,
                    annot.PdfBounds.Y + (h - stampFontSize) * 0.5 + 2,
                    r, g, b, alpha);
                break;
            }

            case AnnotationTool.Image:
            {
                if (annot.ImageBgraPixels is { Length: > 0 } && annot.ImagePixelWidth > 0 && annot.ImagePixelHeight > 0)
                {
                    InsertImageObjectUnsafe(doc, page, annot);
                }
                break;
            }
        }
    }

    private static void WriteDocumentOverlaysUnsafe(
        FpdfDocumentT doc,
        FpdfPageT page,
        int pageNumberOneBased,
        int totalPages,
        DocumentOverlayOptions options)
    {
        var pageWidth = fpdfview.FPDF_GetPageWidth(page);
        var pageHeight = fpdfview.FPDF_GetPageHeight(page);

        if (!string.IsNullOrWhiteSpace(options.HeaderText))
        {
            InsertTextObjectUnsafe(
                doc, page, options.HeaderText.Trim(), 10f,
                x: 36, y: pageHeight - 28,
                80, 80, 80, 220);
        }

        if (!string.IsNullOrWhiteSpace(options.FooterText))
        {
            InsertTextObjectUnsafe(
                doc, page, options.FooterText.Trim(), 10f,
                x: 36, y: 18,
                80, 80, 80, 220);
        }

        if (options.IncludePageNumbers)
        {
            var pageLabel = $"Page {pageNumberOneBased} of {totalPages}";
            InsertTextObjectUnsafe(
                doc, page, pageLabel, 10f,
                x: Math.Max(36, pageWidth - 110), y: 18,
                80, 80, 80, 220);
        }

        if (!string.IsNullOrWhiteSpace(options.WatermarkText))
        {
            var text = options.WatermarkText.Trim();
            var fontSize = (float)Math.Clamp(options.WatermarkFontSize, 16, 120);
            var alpha = (uint)Math.Clamp((int)Math.Round(options.WatermarkOpacity * 255), 15, 220);

            var textObj = fpdf_edit.FPDFPageObjNewTextObj(doc, "Helvetica", fontSize);
            if (textObj is not null && textObj.__Instance != IntPtr.Zero)
            {
                var utf16 = ToNullTerminatedUtf16(text);
                fpdf_edit.FPDFTextSetText(textObj, ref utf16[0]);
                fpdf_edit.FPDFPageObjSetFillColor(textObj, 140, 140, 140, alpha);

                // Rotate 35 degrees around page center
                var rad = 35.0 * Math.PI / 180.0;
                var cos = Math.Cos(rad);
                var sin = Math.Sin(rad);
                var cx = pageWidth * 0.25;
                var cy = pageHeight * 0.42;

                fpdf_edit.FPDFPageObjTransform(textObj, cos, sin, -sin, cos, cx, cy);
                fpdf_edit.FPDFPageInsertObject(page, textObj);
            }
        }
    }

    private static void InsertLinePathUnsafe(
        FpdfPageT page,
        float x1, float y1, float x2, float y2,
        uint r, uint g, uint b, uint a,
        float strokeWidth)
    {
        var path = fpdf_edit.FPDFPageObjCreateNewPath(x1, y1);
        if (path is null || path.__Instance == IntPtr.Zero)
        {
            return;
        }

        fpdf_edit.FPDFPathLineTo(path, x2, y2);
        fpdf_edit.FPDFPageObjSetStrokeColor(path, r, g, b, a);
        fpdf_edit.FPDFPageObjSetStrokeWidth(path, strokeWidth);
        fpdf_edit.FPDFPathSetDrawMode(path, FillModeNone, stroke: 1);
        fpdf_edit.FPDFPageInsertObject(page, path);
    }

    private static void InsertEllipsePathUnsafe(
        FpdfPageT page,
        Rect2D bounds,
        uint r, uint g, uint b, uint a,
        float strokeWidth)
    {
        const int segments = 36;
        var cx = bounds.X + bounds.Width / 2.0;
        var cy = bounds.Y + bounds.Height / 2.0;
        var rx = Math.Max(1.0, bounds.Width / 2.0);
        var ry = Math.Max(1.0, bounds.Height / 2.0);

        var path = fpdf_edit.FPDFPageObjCreateNewPath((float)(cx + rx), (float)cy);
        if (path is null || path.__Instance == IntPtr.Zero)
        {
            return;
        }

        for (var i = 1; i <= segments; i++)
        {
            var theta = (2.0 * Math.PI * i) / segments;
            fpdf_edit.FPDFPathLineTo(path, (float)(cx + rx * Math.Cos(theta)), (float)(cy + ry * Math.Sin(theta)));
        }

        fpdf_edit.FPDFPathClose(path);
        fpdf_edit.FPDFPageObjSetStrokeColor(path, r, g, b, a);
        fpdf_edit.FPDFPageObjSetStrokeWidth(path, strokeWidth);
        fpdf_edit.FPDFPathSetDrawMode(path, FillModeNone, stroke: 1);
        fpdf_edit.FPDFPageInsertObject(page, path);
    }

    private static void InsertTextObjectUnsafe(
        FpdfDocumentT doc,
        FpdfPageT page,
        string text,
        float fontSize,
        double x,
        double y,
        uint r, uint g, uint b, uint a,
        string fontName = "Helvetica")
    {
        var textObj = fpdf_edit.FPDFPageObjNewTextObj(doc, fontName, fontSize);
        if (textObj is null || textObj.__Instance == IntPtr.Zero)
        {
            return;
        }

        var utf16 = ToNullTerminatedUtf16(text);
        fpdf_edit.FPDFTextSetText(textObj, ref utf16[0]);
        fpdf_edit.FPDFPageObjSetFillColor(textObj, r, g, b, a);
        fpdf_edit.FPDFPageObjTransform(textObj, 1, 0, 0, 1, x, y);
        fpdf_edit.FPDFPageInsertObject(page, textObj);
    }

    private static void InsertImageObjectUnsafe(FpdfDocumentT doc, FpdfPageT page, PdfAnnotation annot)
    {
        var imgObj = fpdf_edit.FPDFPageObjNewImageObj(doc);
        if (imgObj is null || imgObj.__Instance == IntPtr.Zero)
        {
            return;
        }

        var bitmap = fpdfview.FPDFBitmapCreate(annot.ImagePixelWidth, annot.ImagePixelHeight, 1);
        if (bitmap is null || bitmap.__Instance == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var dstPtr = fpdfview.FPDFBitmapGetBuffer(bitmap);
            var dstStride = fpdfview.FPDFBitmapGetStride(bitmap);
            var srcStride = annot.ImagePixelWidth * 4;

            if (dstStride == srcStride && annot.ImageBgraPixels!.Length == dstStride * annot.ImagePixelHeight)
            {
                Marshal.Copy(annot.ImageBgraPixels, 0, dstPtr, annot.ImageBgraPixels.Length);
            }
            else
            {
                var copyBytes = Math.Min(dstStride, srcStride);
                for (var y = 0; y < annot.ImagePixelHeight; y++)
                {
                    Marshal.Copy(annot.ImageBgraPixels!, y * srcStride, IntPtr.Add(dstPtr, y * dstStride), copyBytes);
                }
            }

            fpdf_edit.FPDFImageObjSetBitmap(page, 1, imgObj, bitmap);
            fpdf_edit.FPDFPageObjTransform(
                imgObj,
                Math.Max(10, annot.PdfBounds.Width), 0,
                0, Math.Max(10, annot.PdfBounds.Height),
                annot.PdfBounds.X, annot.PdfBounds.Y);
            fpdf_edit.FPDFPageInsertObject(page, imgObj);
        }
        finally
        {
            fpdfview.FPDFBitmapDestroy(bitmap);
        }
    }

    private static ushort[] ToNullTerminatedUtf16(string text)
    {
        var buffer = new ushort[text.Length + 1];
        for (var i = 0; i < text.Length; i++)
        {
            buffer[i] = text[i];
        }
        buffer[text.Length] = 0;
        return buffer;
    }
}
