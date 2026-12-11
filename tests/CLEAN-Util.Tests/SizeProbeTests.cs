using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class SizeProbeTests
{
    [Theory]
    [InlineData("1234\t/var/cache", 1234)]
    [InlineData("1234 /var/cache", 1234)]
    [InlineData("  42  /tmp\n", 42)]
    public void ParsesDuOutput(string output, long expected)
    {
        Assert.True(SizeProbe.TryParseDu(output, out var bytes));
        Assert.Equal(expected, bytes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("du: cannot access '/missing'")]
    [InlineData("-12\t/path")]
    public void RejectsMalformedDuOutput(string output)
    {
        Assert.False(SizeProbe.TryParseDu(output, out _));
    }
}
