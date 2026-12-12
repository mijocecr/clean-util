using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class HumanSizeTests
{
    [Theory]
    [InlineData("0 B", 0)]
    [InlineData("512 B", 512)]
    [InlineData("12345", 12345)]
    [InlineData("1.5 KiB", 1536)]
    [InlineData("1.2 GiB", 1288490189)]
    [InlineData("2,5 GiB", 2684354560)]
    [InlineData("1.113GB (79%)", 1113000000)]
    [InlineData("4.683GB (100%)", 4683000000)]
    [InlineData("374MB (virtual 1.3GB)", 374000000)]
    [InlineData("691.3?MB", 691300000)]
    [InlineData("1.1?GB", 1100000000)]
    [InlineData("4 TiB", 4398046511104)]
    public void ParsesSizesPrintedBySystemTools(string text, long expected)
    {
        Assert.True(HumanSize.TryParse(text, out var bytes));
        Assert.Equal(expected, bytes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12 bananas")]
    [InlineData("-5")]
    [InlineData("GB")]
    public void RejectsMalformedSizes(string text)
    {
        Assert.False(HumanSize.TryParse(text, out _));
        Assert.Equal(0, HumanSize.Parse(text));
    }
}
