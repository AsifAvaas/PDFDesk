using PDFDesk.Core.Models;

namespace PDFDesk.Core.Services;

/// <summary>
/// Reconstructs editable multi-line text blocks from fragmented PDF text runs using a spatial-clustering
/// heuristic (grouping by baseline Y-position, font size similarity, and vertical/horizontal proximity).
/// </summary>
public sealed class TextBlockClusterer
{
    /// <summary>
    /// Groups raw PDF text objects into logical editable <see cref="PdfTextBlock"/> paragraphs.
    /// </summary>
    public IReadOnlyList<PdfTextBlock> Cluster(IReadOnlyList<PdfPageObjectInfo> pageObjects)
    {
        var textRuns = pageObjects
            .Where(o => o.ObjectType == PdfPageObjectType.Text && !string.IsNullOrWhiteSpace(o.Text))
            .OrderByDescending(o => o.PdfBounds.Y) // Top-to-bottom in PDF bottom-left space
            .ThenBy(o => o.PdfBounds.X)            // Left-to-right
            .ToList();

        if (textRuns.Count == 0)
        {
            return [];
        }

        // Step 1: Group runs into horizontal lines by baseline Y proximity
        var lines = new List<List<PdfPageObjectInfo>>();
        foreach (var run in textRuns)
        {
            var matchedLine = lines.FirstOrDefault(line =>
            {
                var anchor = line[0];
                var tolerance = Math.Max(anchor.FontSize, run.FontSize) * 0.45;
                return Math.Abs(anchor.PdfBounds.Y - run.PdfBounds.Y) <= tolerance;
            });

            if (matchedLine is not null)
            {
                matchedLine.Add(run);
            }
            else
            {
                lines.Add([run]);
            }
        }

        // Sort runs within each line left-to-right and build line summaries
        var lineSummaries = lines
            .Select(line =>
            {
                line.Sort((a, b) => a.PdfBounds.X.CompareTo(b.PdfBounds.X));
                var bounds = UnionBounds(line.Select(r => r.PdfBounds));
                var avgFont = line.Average(r => r.FontSize);
                var text = JoinLineRuns(line);
                return (Runs: line, Bounds: bounds, FontSize: avgFont, Text: text);
            })
            .OrderByDescending(l => l.Bounds.Y)
            .ToList();

        // Step 2: Cluster adjacent lines into multi-line paragraphs
        var blocks = new List<List<(List<PdfPageObjectInfo> Runs, Rect2D Bounds, double FontSize, string Text)>>();
        foreach (var line in lineSummaries)
        {
            var matchedBlock = blocks.FirstOrDefault(block =>
            {
                var prev = block[^1];
                var maxFont = Math.Max(prev.FontSize, line.FontSize);
                var fontSimilar = Math.Abs(prev.FontSize - line.FontSize) <= 2.5;
                var verticalGap = prev.Bounds.Y - (line.Bounds.Y + line.Bounds.Height);
                var verticalClose = verticalGap >= -maxFont * 0.5 && verticalGap <= maxFont * 1.65;
                var horizontalOverlap =
                    line.Bounds.X <= prev.Bounds.Right + maxFont * 2.0 &&
                    line.Bounds.Right >= prev.Bounds.X - maxFont * 2.0;

                return fontSimilar && verticalClose && horizontalOverlap;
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
            var indices = allRuns.Select(r => r.ObjectIndex).ToList();
            var bounds = UnionBounds(block.Select(l => l.Bounds));
            var avgFont = allRuns.Average(r => r.FontSize);
            var combinedText = string.Join("\n", block.Select(l => l.Text));
            return new PdfTextBlock(indices, bounds, combinedText, Math.Round(avgFont, 1));
        }).ToList();
    }

    /// <summary>
    /// Wraps multi-line text to fit approximately within <paramref name="maxWidthPoints"/>.
    /// </summary>
    public static IReadOnlyList<string> WrapText(string text, double maxWidthPoints, double fontSize)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var avgCharWidth = Math.Max(3.0, fontSize * 0.52);
        var maxCharsPerLine = Math.Max(10, (int)Math.Floor(Math.Max(60, maxWidthPoints) / avgCharWidth));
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

    private static string JoinLineRuns(List<PdfPageObjectInfo> runs)
    {
        if (runs.Count == 1)
        {
            return runs[0].Text.Trim();
        }

        var parts = new List<string> { runs[0].Text.TrimEnd() };
        for (var i = 1; i < runs.Count; i++)
        {
            var prev = runs[i - 1];
            var curr = runs[i];
            var gap = curr.PdfBounds.X - prev.PdfBounds.Right;
            var spaceThreshold = Math.Max(1.5, prev.FontSize * 0.22);
            if (gap > spaceThreshold && !parts[^1].EndsWith(' ') && !curr.Text.StartsWith(' '))
            {
                parts.Add(" " + curr.Text.TrimStart());
            }
            else
            {
                parts.Add(curr.Text);
            }
        }

        return string.Concat(parts).Trim();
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
