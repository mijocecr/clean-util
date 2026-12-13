using System;
using System.IO;
using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class MountInfoTests
{
    [Fact]
    public void ParsesTheRootEntryAndUnescapesItsFields()
    {
        var mount = MountInfoProbe.Parse(
            "/dev/disk/by-label/My\\040Disk / ext4 rw,noatime 0 0");

        Assert.NotNull(mount);
        Assert.Equal("/dev/disk/by-label/My Disk", mount!.Source);
        Assert.Equal("ext4", mount.FileSystem);
        Assert.Equal("/", mount.MountPoint);
        Assert.Equal("rw,noatime", mount.Options);
    }

    [Fact]
    public void IgnoresEntriesThatDoNotMatchTheMountPoint()
    {
        Assert.Null(MountInfoProbe.Parse("tmpfs /tmp tmpfs rw 0 0"));
    }

    [Fact]
    public void ReadsTheSubvolumeFromTheMountOptions()
    {
        var mount = MountInfoProbe.Parse(
            "/dev/nvme0n1p2 / btrfs rw,noatime,subvolid=256,subvol=/@ 0 0");

        Assert.NotNull(mount);
        Assert.Equal("btrfs", mount!.FileSystem);
        Assert.Equal("/@", mount.Subvolume);
    }

    [Fact]
    public void StripsTheSubvolumeSuffixFromFindmntSource()
    {
        var mount = MountInfoProbe.ParseFindmnt(
            "/dev/nvme0n1p2[/@] btrfs rw,noatime,compress=zstd:1");

        Assert.NotNull(mount);
        Assert.Equal("/dev/nvme0n1p2", mount!.Source);
        Assert.Equal("/@", mount.Subvolume);
        Assert.Equal("rw,noatime,compress=zstd:1,subvol=/@", mount.Options);
    }

    [Fact]
    public void FindsTheRootEntryInAMountsFile()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "clean-util-mounts-" + Guid.NewGuid().ToString("N"));

        try
        {
            File.WriteAllText(
                path,
                "proc /proc proc rw,nosuid 0 0\n" +
                "/dev/sda1 / ext4 rw,noatime 0 0\n" +
                "tmpfs /tmp tmpfs rw 0 0\n");

            var mount = MountInfoProbe.Read("/", path);

            Assert.True(mount.IsAvailable);
            Assert.Equal("/dev/sda1", mount.Source);
            Assert.Equal("ext4", mount.FileSystem);
            Assert.Null(mount.Subvolume);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReturnsUnavailableWhenTheMountsFileCannotBeRead()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "clean-util-missing-" + Guid.NewGuid().ToString("N"));

        var mount = MountInfoProbe.Read("/", path);

        Assert.False(mount.IsAvailable);
    }

    [Fact]
    public void ReadsTheRealRootMount()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var mount = MountInfoProbe.Read();

        Assert.True(mount.IsAvailable);
        Assert.Equal("/", mount.MountPoint);
        Assert.False(string.IsNullOrWhiteSpace(mount.FileSystem));
        Assert.False(string.IsNullOrWhiteSpace(mount.Source));
    }
}
