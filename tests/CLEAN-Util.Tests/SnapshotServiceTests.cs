using System;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class SnapshotServiceTests
{
    [Theory]
    [InlineData("12", 12)]
    [InlineData("12-", 12)]
    [InlineData("12+", 12)]
    [InlineData("12*", 12)]
    [InlineData("", -1)]
    [InlineData("-", -1)]
    [InlineData("abc", -1)]
    public void ParsesSnapshotNumbersWithBtrfsMarkers(string value, int expected)
    {
        Assert.Equal(expected, SnapshotService.ParseSnapshotNumber(value));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("0", 0)]
    [InlineData("12345", 12345)]
    [InlineData("1 KiB", 1024)]
    [InlineData("1.5 KiB", 1536)]
    [InlineData("512 MiB", 512L * 1024 * 1024)]
    [InlineData("1.2 GiB", 1288490189)]
    [InlineData("2,5 GiB", 2684354560)]
    [InlineData("1 GB", 1_000_000_000)]
    [InlineData("4 TiB", 4398046511104)]
    [InlineData("12 bananas", 0)]
    public void ParsesSnapperUsedSpace(string value, long expected)
    {
        Assert.Equal(expected, SnapshotService.ParseSize(value));
    }

    [Theory]
    [InlineData("2026-12-11 08:30:00", 2026, 12, 11, 8, 30, 0)]
    [InlineData("2026-12-11T08:30:00", 2026, 12, 11, 8, 30, 0)]
    public void ParsesSnapperDates(
        string value, int year, int month, int day, int hour, int minute, int second)
    {
        Assert.True(SnapshotService.TryParseDate(value, out var date));
        Assert.Equal(new DateTime(year, month, day, hour, minute, second), date);
    }

    [Theory]
    [InlineData("Quotas on /:\n  Enabled: no\n", false)]
    [InlineData("Quotas on /:\n  Enabled: yes\n", true)]
    [InlineData("Quotas on /:\n  Enabled: yes (rescan needed)\n", true)]
    [InlineData("", false)]
    [InlineData("ERROR: can't list qgroups: quotas not enabled", false)]
    public void ParsesBtrfsQuotaStatus(string output, bool expected)
    {
        Assert.Equal(expected, SnapshotService.IsQuotaEnabled(output));
    }

    [Fact]
    public void ResolvesRootSnapshotToRootMount()
    {
        var resolved = SnapshotService.ResolveQuotaMounts(
            ["/"], ["/", "/home"]);

        Assert.Equal(["/"], resolved);
    }

    [Fact]
    public void ResolvesHomeSnapshotToLongestMount()
    {
        var resolved = SnapshotService.ResolveQuotaMounts(
            ["/home/miguel/.snapshots/12/snapshot"], ["/", "/home"]);

        Assert.Equal(["/home"], resolved);
    }

    [Fact]
    public void ResolvesOnlyRealBtrfsMountsAndDeduplicates()
    {
        var resolved = SnapshotService.ResolveQuotaMounts(
            ["/", "/home/user", "/mnt/not-btrfs"], ["/", "/home", "/home/"]);

        Assert.Equal(["/", "/home"], resolved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("../escape")]
    public void IgnoresUnsafeOrRelativePaths(string path)
    {
        var resolved = SnapshotService.ResolveQuotaMounts([path], ["/"]);

        Assert.Empty(resolved);
    }

    [Fact]
    public void ParsesBtrfsSubvolumeShowMetadata()
    {
        const string output = """
Name:                   snapshot
UUID:                   1234
Parent UUID:            abcd
Received UUID:          -
Creation time:          2026-12-11 08:30:00
Subvolume ID:           300
Generation:             42
Gen at creation:        41
Parent ID:              256
Top level ID:           256
Flags:                  readonly
Snapshot(s):
""";

        Assert.True(SnapshotService.TryParseSubvolumeShow(output, out var created, out bool readOnly));
        Assert.Equal(new DateTime(2026, 12, 11, 8, 30, 0), created);
        Assert.True(readOnly);
    }

    [Fact]
    public void ReportsWritableSubvolumes()
    {
        const string output = """
Creation time:          2026-12-11 08:30:00
Flags:                  -
""";

        Assert.True(SnapshotService.TryParseSubvolumeShow(output, out _, out bool readOnly));
        Assert.False(readOnly);
    }

    [Fact]
    public void RejectsOutputWithoutCreationTime()
    {
        Assert.False(SnapshotService.TryParseSubvolumeShow("Flags: readonly", out _, out _));
    }
}
