using PDFDesk.Core.Models;

namespace PDFDesk.Core.Services;

/// <summary>
/// Reconstructs editable multi-line rich-text blocks from fragmented PDF text runs:
/// - Detects underline strokes drawn underneath text runs and attaches them as <see cref="TextRunSpan.IsUnderline"/>
/// - Preserves per-word Bold, Italic, Underline, and RGB Color spans inside paragraphs
/// - Joins soft-wrapped paragraph lines with spaces for natural MS-Word–style reflow
/// </summary>
public sealed class TextBlockClusterer
{
    public IReadOnlyList<PdfTextBlock> Cluster(IReadOnlyList<PdfPageObjectInfo> pageObjects)
    {
        var textRuns = pageObjects
            .Where(o => o.ObjectType == PdfPageObjectType.Text && !string.IsNullOrWhiteSpace(o.Text))
            .OrderByDescending(o => o.PdfBounds.Y)
            .ThenBy(o => o.PdfBounds.X)
            .ToList();

        if (textRuns.Count == 0)
        {
            return [];
        }

        // Detect thin horizontal Path strokes that represent underlines beneath text runs
        var underlinePaths = pageObjects
            .Where(o => o.ObjectType == PdfPageObjectType.Path &&
                        o.PdfBounds.Height <= 4.0 &&
                        o.PdfBounds.Width >= 8.0)
            .ToList();

        var underlinedRunIndices = new HashSet<int>();
        var associatedUnderlinePathIndices = new Dictionary<int, List<int>>();

        foreach (var run in textRuns)
        {
            foreach (var path in underlinePaths)
            {
                // Underline sits right at or slightly below the text run's bottom edge
                var verticalDist = run.PdfBounds.Y - path.PdfBounds.Bottom;
                var verticallyAligned = verticalDist >= -run.FontSize * 0.35 && verticalDist <= run.FontSize * 0.45;
                if (!verticallyAligned)
                {
                    continue;
                }

                var overlapLeft = Math.Max(run.PdfBounds.Left, path.PdfBounds.Left);
                var overlapRight = Math.Min(run.PdfBounds.Right, path.PdfBounds.Right);
                var overlapWidth = overlapRight - overlapLeft;
                if (overlapWidth >= Math.Min(run.PdfBounds.Width, path.PdfBounds.Width) * 0.65)
                {
                    underlinedRunIndices.Add(run.ObjectIndex);
                    if (!associatedUnderlinePathIndices.TryGetValue(run.ObjectIndex, out var list))
                    {
                        list = [];
                        associatedUnderlinePathIndices[run.ObjectIndex] = list;
                    }
                    if (!list.Contains(path.ObjectIndex))
                    {
                        list.Add(path.ObjectIndex);
                    }
                }
            }
        }

        // Step 1: Group runs on the same baseline with compatible font size AND natural word spacing
        // (splitting wide horizontal column/table gaps so multi-column tables & key-value rows stay separate!)
        var baselineGroups = new List<List<PdfPageObjectInfo>>();
        foreach (var run in textRuns)
        {
            var matched = baselineGroups.FirstOrDefault(line =>
            {
                var anchor = line[0];
                var tolerance = Math.Max(anchor.FontSize, run.FontSize) * 0.45;
                return Math.Abs(anchor.PdfBounds.Y - run.PdfBounds.Y) <= tolerance &&
                       Math.Abs(anchor.FontSize - run.FontSize) <= 2.5;
            });

            if (matched is not null)
            {
                matched.Add(run);
            }
            else
            {
                baselineGroups.Add([run]);
            }
        }

        // Split any baseline group where there is a wide column gap (e.g. 2-column tickets/tables or right-aligned labels)
        var lines = new List<List<PdfPageObjectInfo>>();
        foreach (var group in baselineGroups)
        {
            group.Sort((a, b) => a.PdfBounds.X.CompareTo(b.PdfBounds.X));
            var currentSegment = new List<PdfPageObjectInfo> { group[0] };

            for (var i = 1; i < group.Count; i++)
            {
                var prevRun = group[i - 1];
                var currRun = group[i];
                var hGap = currRun.PdfBounds.X - prevRun.PdfBounds.Right;
                var maxFont = Math.Max(prevRun.FontSize, currRun.FontSize);

                // Split across wide column gaps (> 2.2 × fontSize) or after a standalone "Label :" with noticeable gap
                var isColumnGap = hGap > maxFont * 2.2;
                var isLabelValueSplit = prevRun.Text.TrimEnd().EndsWith(':') && hGap > maxFont * 0.85;

                if (isColumnGap || isLabelValueSplit)
                {
                    lines.Add(currentSegment);
                    currentSegment = [currRun];
                }
                else
                {
                    currentSegment.Add(currRun);
                }
            }

            lines.Add(currentSegment);
        }

        var lineSummaries = lines
            .Select(line =>
            {
                line.Sort((a, b) => a.PdfBounds.X.CompareTo(b.PdfBounds.X));
                var bounds = UnionBounds(line.Select(r => r.PdfBounds));
                var primary = line.OrderByDescending(r => r.Text.Length).First();
                var spans = BuildLineSpans(line, underlinedRunIndices);
                var text = string.Concat(spans.Select(s => s.Text));
                return (
                    Runs: line,
                    Bounds: bounds,
                    FontSize: primary.FontSize,
                    FontFamily: primary.FontFamily,
                    Color: primary.FillColor ?? PdfColor.Black,
                    Spans: spans,
                    Text: text);
            })
            .OrderByDescending(l => l.Bounds.Y)
            .ThenBy(l => l.Bounds.X)
            .ToList();

        // Estimate the page's body prose right margin (from lines that are wide enough to be prose >= 220 pt)
        var wideLines = lineSummaries.Where(l => l.Bounds.Width >= 220.0).ToList();
        var pageBodyRightEdge = wideLines.Count > 0
            ? wideLines.Max(l => l.Bounds.Right)
            : 0.0;

        // Step 2: Cluster ONLY genuine continuous wrapped paragraphs together;
        // keep standalone lines (contact/signature blocks, form fields, table cells, dates, salutations) separate!
        var blocks = new List<List<(
            List<PdfPageObjectInfo> Runs,
            Rect2D Bounds,
            double FontSize,
            string FontFamily,
            PdfColor Color,
            List<TextRunSpan> Spans,
            string Text)>>();

        foreach (var line in lineSummaries)
        {
            var matchedBlock = blocks.FirstOrDefault(block =>
            {
                var prev = block[^1];
                var maxFont = Math.Max(prev.FontSize, line.FontSize);

                // 1. Style must match (font size, family, color — bold/italic may vary per word inside a paragraph)
                var styleMatches =
                    Math.Abs(prev.FontSize - line.FontSize) <= 1.8 &&
                    prev.Color == line.Color &&
                    string.Equals(prev.FontFamily, line.FontFamily, StringComparison.OrdinalIgnoreCase);

                if (!styleMatches)
                {
                    return false;
                }

                // 2. Tight vertical spacing (a blank line or spacious list breaks a paragraph)
                var verticalGap = prev.Bounds.Y - (line.Bounds.Y + line.Bounds.Height);
                if (verticalGap < -maxFont * 0.4 || verticalGap > maxFont * 0.95)
                {
                    return false;
                }

                // 3. Consistent left margin (right-aligned labels / multi-column fields have different X edges)
                var leftDiff = Math.Abs(prev.Bounds.X - line.Bounds.X);
                var isFirstLineIndent = block.Count == 1 &&
                                        prev.Bounds.X > line.Bounds.X &&
                                        (prev.Bounds.X - line.Bounds.X) <= maxFont * 4.0;
                if (leftDiff > maxFont * 1.2 && !isFirstLineIndent)
                {
                    return false;
                }

                // 4. Never merge key-value labels / form rows ("PNR :", "Email: ...", "Phone: ...", "Subject: ...")
                var prevTrimmed = prev.Text.Trim();
                var currTrimmed = line.Text.Trim();
                if (prevTrimmed.EndsWith(':') || LooksLikeKeyValueRow(currTrimmed) || LooksLikeKeyValueRow(prevTrimmed))
                {
                    return false;
                }

                // 5. True Word-Wrap Test:
                // Only merge into a continuous paragraph if the previous line is wide enough to be prose
                // AND the first word of the current line would NOT have fit on the previous line!
                var minProseLineWidth = Math.Max(180.0, maxFont * 15.0);
                if (prev.Bounds.Width < minProseLineWidth)
                {
                    return false;
                }

                var blockRightEdge = block.Max(l => l.Bounds.Right);
                var targetRightEdge = pageBodyRightEdge > blockRightEdge
                    ? pageBodyRightEdge
                    : blockRightEdge;

                var firstWordWidth = EstimateFirstWordWidth(currTrimmed, maxFont);
                var spaceWidth = maxFont * 0.30;

                // If the first word of the next line would easily fit on the previous line with margin to spare,
                // then the previous line ended intentionally (separate line/sentence, NOT a wrapped paragraph)!
                var wouldHaveFitOnPrevLine = (prev.Bounds.Right + spaceWidth + firstWordWidth) < (targetRightEdge - maxFont * 1.8);
                if (wouldHaveFitOnPrevLine)
                {
                    return false;
                }

                return true;
            });

            if (matchedBlock is not null)
            {
                matchedBlock.Add(line);
            }
            else
            {
                blocks.Add([line]);
            }
        }

        return blocks.Select(block =>
        {
            var allRuns = block.SelectMany(l => l.Runs).ToList();
            var indices = new HashSet<int>(allRuns.Select(r => r.ObjectIndex));
            foreach (var r in allRuns)
            {
                if (associatedUnderlinePathIndices.TryGetValue(r.ObjectIndex, out var ulPaths))
                {
                    foreach (var pIdx in ulPaths)
                    {
                        indices.Add(pIdx);
                    }
                }
            }

            var bounds = UnionBounds(block.Select(l => l.Bounds));
            var primary = block[0];

            // Compute exact vertical line-to-line baseline pitch
            var lineHeight = primary.FontSize * 1.25;
            if (block.Count > 1)
            {
                var pitches = new List<double>();
                for (var i = 1; i < block.Count; i++)
                {
                    var pitch = block[i - 1].Bounds.Y - block[i].Bounds.Y;
                    if (pitch > primary.FontSize * 0.7 && pitch < primary.FontSize * 3.0)
                    {
                        pitches.Add(pitch);
                    }
                }

                if (pitches.Count > 0)
                {
                    lineHeight = Math.Round(pitches.Average(), 2);
                }
            }

            // Build combined rich-text spans across lines:
            // Every multi-line block produced by Step 2 is a genuine continuous wrapped paragraph,
            // so join lines with a single space (" ") for clean MS-Word–style reflow and justification!
            var mergedSpans = new List<TextRunSpan>();
            for (var i = 0; i < block.Count; i++)
            {
                if (i > 0)
                {
                    if (mergedSpans.Count > 0 && !mergedSpans[^1].Text.EndsWith(' ') && !mergedSpans[^1].Text.EndsWith('\n'))
                    {
                        var last = mergedSpans[^1];
                        mergedSpans[^1] = last with { Text = last.Text + " " };
                    }
                }

                mergedSpans.AddRange(block[i].Spans);
            }

            var normalizedSpans = MergeAdjacentSpans(mergedSpans);
            var combinedText = string.Concat(normalizedSpans.Select(s => s.Text));

            var totalChars = Math.Max(1, normalizedSpans.Sum(s => s.Text.Length));
            var boldChars = normalizedSpans.Where(s => s.IsBold).Sum(s => s.Text.Length);
            var italicChars = normalizedSpans.Where(s => s.IsItalic).Sum(s => s.Text.Length);
            var underlineChars = normalizedSpans.Where(s => s.IsUnderline).Sum(s => s.Text.Length);

            return new PdfTextBlock(
                ObjectIndices: indices.ToList(),
                PdfBounds: bounds,
                Text: combinedText,
                FontSize: Math.Round(primary.FontSize, 1),
                FontFamily: primary.FontFamily,
                IsBold: boldChars > totalChars * 0.75,
                IsItalic: italicChars > totalChars * 0.75,
                TextColor: primary.Color,
                LineHeight: lineHeight,
                Spans: normalizedSpans,
                IsUnderline: underlineChars > totalChars * 0.75);
        }).ToList();
    }

    public static List<TextRunSpan> MergeAdjacentSpans(IEnumerable<TextRunSpan> spans)
    {
        var result = new List<TextRunSpan>();
        foreach (var span in spans)
        {
            if (string.IsNullOrEmpty(span.Text))
            {
                continue;
            }

            if (result.Count > 0 &&
                result[^1].IsBold == span.IsBold &&
                result[^1].IsItalic == span.IsItalic &&
                result[^1].IsUnderline == span.IsUnderline &&
                result[^1].Color == span.Color)
            {
                result[^1] = result[^1] with { Text = result[^1].Text + span.Text };
            }
            else
            {
                result.Add(span);
            }
        }

        return result;
    }

    public static IReadOnlyList<string> WrapText(string text, double maxWidthPoints, double fontSize)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var avgCharWidth = Math.Max(3.0, fontSize * 0.43);
        var maxCharsPerLine = Math.Max(12, (int)Math.Ceiling((Math.Max(60, maxWidthPoints) * 1.04) / avgCharWidth));
        var result = new List<string>();

        foreach (var rawParagraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawParagraph.Length <= maxCharsPerLine)
            {
                result.Add(rawParagraph);
                continue;
            }

            var words = rawParagraph.Split(' ');
            var current = string.Empty;
            foreach (var word in words)
            {
                if (string.IsNullOrEmpty(current))
                {
                    current = word;
                }
                else if (current.Length + 1 + word.Length <= maxCharsPerLine)
                {
                    current += " " + word;
                }
                else
                {
                    result.Add(current);
                    current = word;
                }
            }

            if (!string.IsNullOrEmpty(current))
            {
                result.Add(current);
            }
        }

        return result;
    }

    private static List<TextRunSpan> BuildLineSpans(List<PdfPageObjectInfo> runs, HashSet<int> underlinedRunIndices)
    {
        var spans = new List<TextRunSpan>();
        for (var i = 0; i < runs.Count; i++)
        {
            var curr = runs[i];
            var text = curr.Text;
            if (i > 0)
            {
                var prev = runs[i - 1];
                var gap = curr.PdfBounds.X - prev.PdfBounds.Right;
                var spaceThreshold = Math.Max(1.5, prev.FontSize * 0.22);
                if (gap > spaceThreshold &&
                    !(spans.Count > 0 && spans[^1].Text.EndsWith(' ')) &&
                    !text.StartsWith(' '))
                {
                    text = " " + text;
                }
            }

            spans.Add(new TextRunSpan(
                Text: text,
                IsBold: curr.IsBold,
                IsItalic: curr.IsItalic,
                IsUnderline: underlinedRunIndices.Contains(curr.ObjectIndex),
                Color: curr.FillColor ?? PdfColor.Black));
        }

        return MergeAdjacentSpans(spans);
    }

    private static bool LooksLikeKeyValueRow(string trimmedLine)
    {
        if (string.IsNullOrWhiteSpace(trimmedLine))
        {
            return false;
        }

        var colonIdx = trimmedLine.IndexOf(':');
        if (colonIdx <= 0 || colonIdx > 28)
        {
            return false;
        }

        var label = trimmedLine[..colonIdx].Trim();
        if (label.Length == 0 || label.Contains('.') || label.Contains(','))
        {
            return false;
        }

        var wordCount = label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return wordCount <= 4;
    }

    private static double EstimateFirstWordWidth(string trimmedLine, double fontSize)
    {
        if (string.IsNullOrWhiteSpace(trimmedLine))
        {
            return 0.0;
        }

        var spaceIdx = trimmedLine.IndexOf(' ');
        var firstWordLen = spaceIdx > 0 ? spaceIdx : trimmedLine.Length;
        return Math.Max(1, firstWordLen) * fontSize * 0.48;
    }

    private static Rect2D UnionBounds(IEnumerable<Rect2D> rects)
    {
        var minX = double.MaxValue;
        var minY = double.MaxValue;
        var maxX = double.MinValue;
        var maxY = double.MinValue;

        foreach (var r in rects)
        {
            minX = Math.Min(minX, r.X);
            minY = Math.Min(minY, r.Y);
            maxX = Math.Max(maxX, r.Right);
            maxY = Math.Max(maxY, r.Bottom);
        }

        return new Rect2D(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }
}
