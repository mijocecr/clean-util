using CLEAN_Util.Models;
using Xunit;

namespace CLEAN_Util.Tests;

public class SystemProfileTests
{
    [Fact]
    public void IsBtrfs_IsCaseInsensitive()
    {
        var profile = new SystemProfile { RootFilesystem = "BTRFS" };

        Assert.True(profile.IsBtrfs);
    }

    [Fact]
    public void HasPackageManager_IsFalseWhenEmpty()
    {
        var profile = new SystemProfile();

        Assert.False(profile.HasPackageManager);
    }

    [Fact]
    public void FilesystemDetailIncludesTheRootDevice()
    {
        var profile = new SystemProfile
        {
            RootFilesystem = "btrfs",
            RootDevice = "/dev/nvme0n1p2",
            FilesystemSummary = "btrfs"
        };

        Assert.Equal("btrfs (/dev/nvme0n1p2)", profile.FilesystemDetail);
    }

    [Fact]
    public void FilesystemDetailFallsBackToTheTypeWithoutADevice()
    {
        var profile = new SystemProfile
        {
            RootFilesystem = "ext4",
            FilesystemSummary = "ext4"
        };

        Assert.Equal("ext4", profile.FilesystemDetail);
    }
}
