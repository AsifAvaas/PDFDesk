namespace PDFDesk.Core.Services;

/// <summary>
/// Parses human-readable 1-based page range expressions (e.g., "1-3, 5, 8-10")
/// into ordered 0-based page indices.
/// </summary>
public static class PageRangeParser
{
    /// <summary>
    /// Parses a 1-based page range expression against <paramref name="totalPages"/>.
    /// Supports single pages ("3"), ascending ranges ("1-4"), and descending ranges ("5-2").
    /// </summary>
    public static IReadOnlyList<int> Parse(string expression, int totalPages)
    {
        if (totalPages <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalPages), "Document must have at least one page.");
        }

        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new FormatException("Page range cannot be empty. Example: 1-3, 5, 8-10");
        }

        var result = new List<int>();
        var segments = expression.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            throw new FormatException("Page range cannot be empty.");
        }

        foreach (var segment in segments)
        {
            var dashIndex = segment.IndexOf('-');
            if (dashIndex < 0)
            {
                var pageNum = ParseSinglePageNumber(segment, totalPages);
                result.Add(pageNum - 1);
            }
            else
            {
                var parts = segment.Split('-', StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || string.IsNullOrEmpty(parts[0]) || string.IsNullOrEmpty(parts[1]))
                {
                    throw new FormatException($"Invalid page range segment: '{segment}'.");
                }

                var start = ParseSinglePageNumber(parts[0], totalPages);
                var end = ParseSinglePageNumber(parts[1], totalPages);

                if (start <= end)
                {
                    for (var p = start; p <= end; p++)
                    {
                        result.Add(p - 1);
                    }
                }
                else
                {
                    for (var p = start; p >= end; p--)
                    {
                        result.Add(p - 1);
                    }
                }
            }
        }

        return result;
    }

    private static int ParseSinglePageNumber(string token, int totalPages)
    {
        if (!int.TryParse(token, out var pageNum))
        {
            throw new FormatException($"'{token}' is not a valid page number.");
        }

        if (pageNum < 1 || pageNum > totalPages)
        {
            throw new ArgumentOutOfRangeException(
                nameof(token),
                $"Page number {pageNum} is out of range (1..{totalPages}).");
        }

        return pageNum;
    }
}
