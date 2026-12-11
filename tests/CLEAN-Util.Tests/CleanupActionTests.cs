using System;
using System.IO;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class CleanupActionTests
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("/")]
    [InlineData("/home")]
    [InlineData("/root")]
    [InlineData("/usr")]
    [InlineData("/var")]
    [InlineData("/etc")]
    [InlineData("/boot")]
    [InlineData("/tmp")]
    public void RejectsUnsafeDirectories(string path)
    {
        Assert.False(DeleteContentsAction.IsSafeDirectory(path));
    }

    [Fact]
    public void RejectsTheUserHomeItself()
    {
        Assert.False(DeleteContentsAction.IsSafeDirectory(Home));
    }

    [Fact]
    public void AcceptsAUserCacheBelowHome()
    {
        string path = Path.Combine(Home, ".cache", "pip");
        Assert.True(DeleteContentsAction.IsSafeDirectory(path));
    }

    [Fact]
    public void AcceptsAPackageCacheBelowVar()
    {
        Assert.True(DeleteContentsAction.IsSafeDirectory("/var/cache/pacman/pkg"));
    }

    [Fact]
    public void SnapshotLabelsDistinguishSnapperAndNative()
    {
        var snapper = new BtrfsSnapshot
        {
            SnapshotPath = "/.snapshots/12/snapshot",
            SubvolumePath = "/",
            CreatedAt = new DateTime(2026, 12, 11, 8, 30, 0),
            Details = "snapper · single",
            Backend = SnapshotBackend.Snapper,
            SnapperConfig = "root",
            SnapperNumber = 12
        };

        var native = new BtrfsSnapshot
        {
            SnapshotPath = "/home/.snapshots/manual/snapshot",
            SubvolumePath = "/home",
            CreatedAt = new DateTime(2026, 12, 11, 8, 30, 0),
            Details = "btrfs · native snapshot",
            Backend = SnapshotBackend.Btrfs
        };

        Assert.Equal("#12", snapper.DisplayLabel);
        Assert.Equal("native", native.DisplayLabel);
        Assert.Equal("snapper", snapper.SourceLabel);
        Assert.Equal("btrfs", native.SourceLabel);
    }

    [Fact]
    public void CommandActionsExposeTheExactCommandAndObjectPath()
    {
        var action = new CommandAction(
            "docker rm 0123456789ab",
            asRoot: true,
            measurementPaths: ["/var/lib/docker"],
            description: "Remove stopped container web",
            previewPaths: ["/var/lib/docker/containers/0123456789ab"]);

        Assert.Equal(["docker rm 0123456789ab"], action.Commands);
        Assert.Equal(["/var/lib/docker/containers/0123456789ab"], action.PreviewPaths);
        Assert.Equal(["/var/lib/docker"], action.MeasurementPaths);
    }

    [Fact]
    public void DeleteActionsFallBackToTheirMeasurementPathsInThePreview()
    {
        string path = Path.Combine(Home, ".cache", "pip");
        var action = new DeleteContentsAction([path], asRoot: false, "Clear pip cache");

        Assert.Empty(action.Commands);
        Assert.Equal([path], action.PreviewPaths);
    }
}
