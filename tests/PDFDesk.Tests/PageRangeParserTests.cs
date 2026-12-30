using PDFDesk.Core.Services;

namespace PDFDesk.Tests;

public sealed class PageRangeParserTests
{
    [Fact]
    public void Parse_ComplexRangeExpression_ReturnsExpectedZeroBasedIndices()
    {
        var indices = PageRangeParser.Parse("1-3, 5, 8-10", totalPages: 12);
        Assert.Equal([0, 1, 2, 4, 7, 8, 9], indices);
    }

    [Fact]
    public void Parse_DescendingRange_PreservesDescendingOrder()
    {
        var indices = PageRangeParser.Parse("4-2", totalPages: 5);
        Assert.Equal([3, 2, 1], indices);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1-")]
    [InlineData("-3")]
    public void Parse_MalformedExpression_ThrowsFormatException(string expr)
    {
        Assert.Throws<FormatException>(() => PageRangeParser.Parse(expr, totalPages: 10));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("1-15")]
    public void Parse_OutOfRangePage_ThrowsArgumentOutOfRangeException(string expr)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PageRangeParser.Parse(expr, totalPages: 10));
    }
}
