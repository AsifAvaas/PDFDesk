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
        var objectsToRemove = new HashSet<IntPtr>();
        var removeList = new List<FpdfPageobjectT>();
        var totalObjects = fpdf_edit.FPDFPageCountObjects(page);

        void MarkForRemoval(FpdfPageobjectT obj)
        {
            if (obj is not null && obj.__Instance != IntPtr.Zero && objectsToRemove.Add(obj.__Instance))
            {
                removeList.Add(obj);
            }
        }

        foreach (var edit in edits)
        {
            var isTextReplacement = edit.ReplacementText is not null;

            if (edit.IsDeleted || isTextReplacement)
            {
                // 1. Remove by recorded object indices
                foreach (var idx in edit.ObjectIndices)
                {
                    if (idx >= 0 && idx < totalObjects)
                    {
                        var obj = fpdf_edit.FPDFPageGetObject(page, idx);
                        if (obj is not null)
                        {
                            MarkForRemoval(obj);
                        }
                    }
                }

                // 2. Also remove any native text object whose center lies inside OriginalPdfBounds
                // (protects against index shifts after FPDF_ImportPages so original text never ghosts underneath!)
                if (edit.ObjectType == PdfPageObjectType.Text)
                {
                    var orig = edit.OriginalPdfBounds;
                    for (var i = 0; i < totalObjects; i++)
                    {
                        var obj = fpdf_edit.FPDFPageGetObject(page, i);
                        if (obj is null || obj.__Instance == IntPtr.Zero)
                        {
                            continue;
                        }

                        if (fpdf_edit.FPDFPageObjGetType(obj) != (int)PdfPageObjectType.Text)
                        {
                            continue;
                        }

                        float l = 0, b = 0, r = 0, t = 0;
                        if (fpdf_edit.FPDFPageObjGetBounds(obj, ref l, ref b, ref r, ref t) == 0)
                        {
                            continue;
                        }

                        var cx = (l + r) * 0.5;
                        var cy = (b + t) * 0.5;
                        if (cx >= orig.Left - 2 && cx <= orig.Right + 2 &&
                            cy >= orig.Top - 2 && cy <= orig.Bottom + 2)
                        {
                            MarkForRemoval(obj);
                        }
                    }
                }
            }
            else
            {
                // Direct move / scale / rotate on existing non-text PDF objects (images, vectors)
                var cx = edit.OriginalPdfBounds.X + edit.OriginalPdfBounds.Width * 0.5;
                var cy = edit.OriginalPdfBounds.Y + edit.OriginalPdfBounds.Height * 0.5;
                var rad = -edit.RotationDegrees * Math.PI / 180.0;
                var cos = Math.Cos(rad);
                var sin = Math.Sin(rad);
                var sx = Math.Clamp(edit.ScaleX, 0.1, 10.0);
                var sy = Math.Clamp(edit.ScaleY, 0.1, 10.0);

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
        foreach (var obj in removeList)
        {
            fpdf_edit.FPDFPageRemoveObject(page, obj);
        }

        // Insert replacement text blocks using metric-compatible standard font fallback
        foreach (var edit in edits.Where(e => !e.IsDeleted && e.ReplacementText is not null))
        {
            var bounds = edit.OriginalPdfBounds;
            var targetX = bounds.X + edit.DeltaX;
            var targetY = bounds.Y + edit.DeltaY;

            // Always mask original background if requested (e.g., scanned pages or Form XObject fallback)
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
            var lineHeight = edit.LineHeight > fontSize * 0.6 ? edit.LineHeight : fontSize * 1.25;
            var targetWidth = Math.Max(40, bounds.Width * Math.Clamp(edit.ScaleX, 0.25, 6.0));
            // Compute exact first-line baseline from the box's ascender top (targetY + bounds.Height - 0.78 * fontSize).
            // Never clamp upward to +0.85 * fontSize, which shifted single-line text fields noticeably higher!
            var topY = targetY + Math.Max(0.0, bounds.Height - fontSize * 0.78);

            var spansToWrite = edit.RichSpans is { Count: > 0 }
                ? edit.RichSpans
                : [new TextRunSpan(edit.ReplacementText!, edit.IsBold, edit.IsItalic, edit.IsUnderline, edit.TextColor)];

            WriteRichSpansWrappedUnsafe(
                doc, page, spansToWrite, edit.FontFamily, fontSize, lineHeight,
                targetX, topY, targetWidth, edit.TextColor, edit.Alignment);
        }
    }

    private readonly record struct StyledWord(
        string Text,
        bool IsBold,
        bool IsItalic,
        bool IsUnderline,
        PdfColor Color,
        double MeasuredWidth,
        bool GluedToPrevious);

    private static void WriteRichSpansWrappedUnsafe(
        FpdfDocumentT doc,
        FpdfPageT page,
        IReadOnlyList<TextRunSpan> spans,
        string fontFamily,
        float fontSize,
        double lineHeight,
        double startX,
        double topY,
        double maxWidthPoints,
        PdfColor defaultColor,
        PdfTextAlignment alignment)
    {
        var fontCache = new Dictionary<(bool Bold, bool Italic), FpdfFontT?>();
        var widthCache = new Dictionary<(string Text, bool Bold, bool Italic), double>();

        FpdfFontT? GetOrLoadFont(bool bold, bool italic)
        {
            var key = (bold, italic);
            if (!fontCache.TryGetValue(key, out var loaded))
            {
                loaded = TryLoadSystemTrueTypeFontUnsafe(doc, fontFamily, bold, italic);
                fontCache[key] = loaded;
            }
            return loaded;
        }

        double MeasureExactWordWidth(string text, bool bold, bool italic)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0.0;
            }

            var key = (text, bold, italic);
            if (widthCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var measured = text.Length * fontSize * (bold ? 0.47 : 0.43);
            var loadedTtf = GetOrLoadFont(bold, italic);
            var tempObj = loadedTtf is not null && loadedTtf.__Instance != IntPtr.Zero
                ? fpdf_edit.FPDFPageObjCreateTextObj(doc, loadedTtf, fontSize)
                : fpdf_edit.FPDFPageObjNewTextObj(doc, ResolveStandardPdfFont(fontFamily, bold, italic), fontSize);

            if (tempObj is not null && tempObj.__Instance != IntPtr.Zero)
            {
                var utf16 = ToNullTerminatedUtf16(text);
                fpdf_edit.FPDFTextSetText(tempObj, ref utf16[0]);
                float l = 0, bt = 0, rt = 0, tp = 0;
                if (fpdf_edit.FPDFPageObjGetBounds(tempObj, ref l, ref bt, ref rt, ref tp) != 0 && rt > l)
                {
                    measured = rt - l;
                }
                fpdf_edit.FPDFPageObjDestroy(tempObj);
            }

            widthCache[key] = measured;
            return measured;
        }

        try
        {
            var baseSpaceWidth = fontSize * 0.27;
            var wrappedLines = WrapRichSpansExact(spans, maxWidthPoints, baseSpaceWidth, defaultColor, MeasureExactWordWidth);

            for (var lineIdx = 0; lineIdx < wrappedLines.Count; lineIdx++)
            {
                var (words, endsParagraph) = wrappedLines[lineIdx];
                if (words.Count == 0)
                {
                    continue;
                }

                var lineY = topY - lineIdx * lineHeight;

                // Count actual inter-word space gaps (non-glued word transitions) and exact total word widths
                var wordGapCount = 0;
                var totalWordsWidth = 0.0;
                for (var w = 0; w < words.Count; w++)
                {
                    totalWordsWidth += words[w].MeasuredWidth;
                    if (w > 0 && !words[w].GluedToPrevious)
                    {
                        wordGapCount++;
                    }
                }

                var naturalLineWidth = totalWordsWidth + wordGapCount * baseSpaceWidth;
                var effectiveSpaceWidth = baseSpaceWidth;
                var cursorX = startX;

                switch (alignment)
                {
                    case PdfTextAlignment.Center:
                        cursorX = startX + Math.Max(0.0, (maxWidthPoints - naturalLineWidth) * 0.5);
                        break;

                    case PdfTextAlignment.Right:
                        cursorX = startX + Math.Max(0.0, maxWidthPoints - naturalLineWidth);
                        break;

                    case PdfTextAlignment.Justify when !endsParagraph && lineIdx < wrappedLines.Count - 1 && wordGapCount > 0:
                        if (maxWidthPoints > totalWordsWidth)
                        {
                            var exactGap = (maxWidthPoints - totalWordsWidth) / wordGapCount;
                            effectiveSpaceWidth = Math.Clamp(exactGap, baseSpaceWidth * 0.55, fontSize * 2.5);
                        }
                        break;
                }

                double? activeUnderlineStart = null;
                PdfColor activeUnderlineColor = defaultColor;
                var prevRightX = cursorX;

                for (var w = 0; w < words.Count; w++)
                {
                    var word = words[w];
                    if (w > 0 && !word.GluedToPrevious)
                    {
                        cursorX += effectiveSpaceWidth;
                    }

                    // Close previous underline run if this word is not underlined
                    if (!word.IsUnderline && activeUnderlineStart is { } ulStart)
                    {
                        InsertLinePathUnsafe(
                            page,
                            (float)ulStart,
                            (float)(lineY - Math.Max(1.5, fontSize * 0.14)),
                            (float)prevRightX,
                            (float)(lineY - Math.Max(1.5, fontSize * 0.14)),
                            activeUnderlineColor.R, activeUnderlineColor.G, activeUnderlineColor.B, activeUnderlineColor.A,
                            Math.Max(0.75f, fontSize * 0.065f));
                        activeUnderlineStart = null;
                    }

                    if (word.IsUnderline && activeUnderlineStart is null)
                    {
                        activeUnderlineStart = cursorX;
                        activeUnderlineColor = word.Color;
                    }

                    var loadedTtf = GetOrLoadFont(word.IsBold, word.IsItalic);
                    var textObj = loadedTtf is not null && loadedTtf.__Instance != IntPtr.Zero
                        ? fpdf_edit.FPDFPageObjCreateTextObj(doc, loadedTtf, fontSize)
                        : fpdf_edit.FPDFPageObjNewTextObj(doc, ResolveStandardPdfFont(fontFamily, word.IsBold, word.IsItalic), fontSize);

                    if (textObj is not null && textObj.__Instance != IntPtr.Zero)
                    {
                        var utf16 = ToNullTerminatedUtf16(word.Text);
                        fpdf_edit.FPDFTextSetText(textObj, ref utf16[0]);
                        fpdf_edit.FPDFPageObjSetFillColor(textObj, word.Color.R, word.Color.G, word.Color.B, word.Color.A);
                        fpdf_edit.FPDFPageObjTransform(textObj, 1, 0, 0, 1, cursorX, lineY);
                        fpdf_edit.FPDFPageInsertObject(page, textObj);

                        float l = 0, bt = 0, rt = 0, tp = 0;
                        if (fpdf_edit.FPDFPageObjGetBounds(textObj, ref l, ref bt, ref rt, ref tp) != 0 && rt > l)
                        {
                            cursorX = rt;
                        }
                        else
                        {
                            cursorX += word.MeasuredWidth;
                        }
                    }

                    prevRightX = cursorX;
                }

                if (activeUnderlineStart is { } finalUlStart && prevRightX > finalUlStart + 1)
                {
                    InsertLinePathUnsafe(
                        page,
                        (float)finalUlStart,
                        (float)(lineY - Math.Max(1.5, fontSize * 0.14)),
                        (float)prevRightX,
                        (float)(lineY - Math.Max(1.5, fontSize * 0.14)),
                        activeUnderlineColor.R, activeUnderlineColor.G, activeUnderlineColor.B, activeUnderlineColor.A,
                        Math.Max(0.75f, fontSize * 0.065f));
                }
            }
        }
        finally
        {
            foreach (var font in fontCache.Values)
            {
                if (font is not null && font.__Instance != IntPtr.Zero)
                {
                    fpdf_edit.FPDFFontClose(font);
                }
            }
        }
    }

    private static List<(List<StyledWord> Words, bool EndsParagraph)> WrapRichSpansExact(
        IReadOnlyList<TextRunSpan> spans,
        double maxWidthPoints,
        double baseSpaceWidth,
        PdfColor defaultColor,
        Func<string, bool, bool, double> measureWordWidth)
    {
        var lines = new List<(List<StyledWord> Words, bool EndsParagraph)>();
        var currentLine = new List<StyledWord>();
        var currentWidth = 0.0;
        var limit = Math.Max(40.0, maxWidthPoints);
        var pendingSpace = false;

        foreach (var span in spans)
        {
            var color = span.Color ?? defaultColor;
            var normalized = span.Text.Replace("\r\n", "\n");
            var hardParts = normalized.Split('\n');

            for (var p = 0; p < hardParts.Length; p++)
            {
                if (p > 0)
                {
                    lines.Add((currentLine, EndsParagraph: true));
                    currentLine = [];
                    currentWidth = 0.0;
                    pendingSpace = false;
                }

                var part = hardParts[p];
                if (string.IsNullOrEmpty(part))
                {
                    continue;
                }

                var tokens = SplitKeepingSpaces(part);
                foreach (var token in tokens)
                {
                    if (token == " ")
                    {
                        if (currentLine.Count > 0)
                        {
                            pendingSpace = true;
                        }
                        continue;
                    }

                    var wordW = measureWordWidth(token, span.IsBold, span.IsItalic);
                    var glued = currentLine.Count > 0 && !pendingSpace;
                    var gap = glued || currentLine.Count == 0 ? 0.0 : baseSpaceWidth;

                    if (currentLine.Count > 0 && !glued && currentWidth + gap + wordW > limit)
                    {
                        lines.Add((currentLine, EndsParagraph: false));
                        currentLine = [];
                        currentWidth = 0.0;
                        glued = false;
                        gap = 0.0;
                    }

                    currentLine.Add(new StyledWord(token, span.IsBold, span.IsItalic, span.IsUnderline, color, wordW, glued));
                    currentWidth += gap + wordW;
                    pendingSpace = false;
                }
            }
        }

        if (currentLine.Count > 0 || lines.Count == 0)
        {
            lines.Add((currentLine, EndsParagraph: true));
        }

        return lines;
    }

    private static List<string> SplitKeepingSpaces(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == ' ')
            {
                tokens.Add(" ");
                i++;
            }
            else
            {
                var start = i;
                while (i < text.Length && text[i] != ' ')
                {
                    i++;
                }
                tokens.Add(text[start..i]);
            }
        }
        return tokens;
    }

    private static unsafe FpdfFontT? TryLoadSystemTrueTypeFontUnsafe(
        FpdfDocumentT doc,
        string fontFamily,
        bool isBold,
        bool isItalic)
    {
        var fontPath = ResolveSystemTrueTypeFontPath(fontFamily, isBold, isItalic);
        if (string.IsNullOrWhiteSpace(fontPath) || !File.Exists(fontPath))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(fontPath);
            if (bytes.Length == 0)
            {
                return null;
            }

            fixed (byte* ptr = bytes)
            {
                // font_type = 2 (FPDF_FONT_TRUETYPE), cid = 1 (supports full Unicode glyphs)
                var loaded = fpdf_edit.FPDFTextLoadFont(doc, ptr, (uint)bytes.Length, font_type: 2, cid: 1);
                return loaded is not null && loaded.__Instance != IntPtr.Zero ? loaded : null;
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveSystemTrueTypeFontPath(string fontFamily, bool isBold, bool isItalic)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrWhiteSpace(fontsDir) || !Directory.Exists(fontsDir))
        {
            return null;
        }

        var fam = (fontFamily ?? "Arial").Trim().ToLowerInvariant();
        string[] candidates = fam switch
        {
            var s when s.Contains("calibri") => (isBold, isItalic) switch
            {
                (true, true) => ["calibriz.ttf", "arialbi.ttf"],
                (true, false) => ["calibrib.ttf", "arialbd.ttf"],
                (false, true) => ["calibrii.ttf", "ariali.ttf"],
                _ => ["calibri.ttf", "arial.ttf"]
            },
            var s when s.Contains("segoe") => (isBold, isItalic) switch
            {
                (true, true) => ["segoeuiz.ttf", "arialbi.ttf"],
                (true, false) => ["segoeuib.ttf", "arialbd.ttf"],
                (false, true) => ["segoeuii.ttf", "ariali.ttf"],
                _ => ["segoeui.ttf", "arial.ttf"]
            },
            var s when s.Contains("times") || s.Contains("cambria") || s.Contains("serif") => (isBold, isItalic) switch
            {
                (true, true) => ["timesbi.ttf"],
                (true, false) => ["timesbd.ttf"],
                (false, true) => ["timesi.ttf"],
                _ => ["times.ttf"]
            },
            var s when s.Contains("georgia") => (isBold, isItalic) switch
            {
                (true, true) => ["georgiaz.ttf", "timesbi.ttf"],
                (true, false) => ["georgiab.ttf", "timesbd.ttf"],
                (false, true) => ["georgiai.ttf", "timesi.ttf"],
                _ => ["georgia.ttf", "times.ttf"]
            },
            var s when s.Contains("verdana") => (isBold, isItalic) switch
            {
                (true, true) => ["verdanaz.ttf", "arialbi.ttf"],
                (true, false) => ["verdanab.ttf", "arialbd.ttf"],
                (false, true) => ["verdanai.ttf", "ariali.ttf"],
                _ => ["verdana.ttf", "arial.ttf"]
            },
            var s when s.Contains("tahoma") => (isBold, isItalic) switch
            {
                (true, _) => ["tahomabd.ttf", "arialbd.ttf"],
                _ => ["tahoma.ttf", "arial.ttf"]
            },
            var s when s.Contains("consolas") || s.Contains("courier") || s.Contains("mono") => (isBold, isItalic) switch
            {
                (true, true) => ["consolaz.ttf", "courbi.ttf"],
                (true, false) => ["consolab.ttf", "courbd.ttf"],
                (false, true) => ["consolai.ttf", "couri.ttf"],
                _ => ["consola.ttf", "cour.ttf"]
            },
            _ => (isBold, isItalic) switch
            {
                (true, true) => ["arialbi.ttf"],
                (true, false) => ["arialbd.ttf"],
                (false, true) => ["ariali.ttf"],
                _ => ["arial.ttf"]
            }
        };

        foreach (var file in candidates)
        {
            var full = Path.Combine(fontsDir, file);
            if (File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    private static string ResolveStandardPdfFont(string family, bool bold, bool italic)
    {
        var fam = (family ?? "Helvetica").Trim().ToLowerInvariant();
        if (fam.Contains("times") || fam.Contains("serif"))
        {
            return (bold, italic) switch
            {
                (true, true) => "Times-BoldItalic",
                (true, false) => "Times-Bold",
                (false, true) => "Times-Italic",
                _ => "Times-Roman"
            };
        }

        if (fam.Contains("courier") || fam.Contains("mono"))
        {
            return (bold, italic) switch
            {
                (true, true) => "Courier-BoldOblique",
                (true, false) => "Courier-Bold",
                (false, true) => "Courier-Oblique",
                _ => "Courier"
            };
        }

        return (bold, italic) switch
        {
            (true, true) => "Helvetica-BoldOblique",
            (true, false) => "Helvetica-Bold",
            (false, true) => "Helvetica-Oblique",
            _ => "Helvetica"
        };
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
