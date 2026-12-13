using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using Xunit;

namespace CLEAN_Util.Tests;

public class DiskUsageTests
{
    [Fact]
    public void ComputesUsedSpaceAndPercentage()
    {
        var usage = DiskUsage.From(1000, 250);

        Assert.True(usage.IsAvailable);
        Assert.Equal(750, usage.UsedBytes);
        Assert.Equal(75, usage.UsedPercent, 3);
    }

    [Fact]
    public void ClampsFreeSpaceToTheTotal()
    {
        var usage = DiskUsage.From(1000, 5000);

        Assert.Equal(1000, usage.FreeBytes);
        Assert.Equal(0, usage.UsedBytes);
        Assert.Equal(0, usage.UsedPercent, 3);
    }

    [Fact]
    public void TreatsInvalidTotalsAsUnavailable()
    {
        var usage = DiskUsage.From(0, 100);

        Assert.Same(DiskUsage.Unavailable, usage);
        Assert.False(usage.IsAvailable);
        Assert.Equal(0, usage.UsedPercent, 3);
    }

    [Fact]
    public void ReadsTheRealRootFilesystem()
    {
        var usage = DiskUsageProbe.Read(DiskUsageProbe.SystemMountPoint);

        Assert.True(usage.IsAvailable);
        Assert.True(usage.TotalBytes > 0);
        Assert.InRange(usage.UsedPercent, 0, 100);
    }

    [Fact]
    public void ReturnsUnavailableForAnInvalidMountPoint()
    {
        var usage = DiskUsageProbe.Read(string.Empty);

        Assert.False(usage.IsAvailable);
    }
}
