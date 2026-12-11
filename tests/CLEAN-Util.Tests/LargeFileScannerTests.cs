using System;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class LargeFileScannerTests
{
    [Fact]
    public void ParsesFindOutput()
    {
        const string line = "1073741824\t1700000000.5\t/home/miguel/disk.iso";

        Assert.True(LargeFileScanner.TryParseFindLine(line, out var file));
        Assert.Equal("/home/miguel/disk.iso", file.FullPath);
        Assert.Equal(1073741824, file.SizeBytes);
        Assert.Equal("Disk image", file.Kind);
        Assert.True(file.ModifiedAt > DateTime.UnixEpoch);
    }

    [Fact]
    public void ParsesPathsContainingTabs()
    {
        const string line = "2147483648\t1700000000\t/mnt/odd\tname.qcow2";

        Assert.True(LargeFileScanner.TryParseFindLine(line, out var file));
        Assert.Equal("/mnt/odd\tname.qcow2", file.FullPath);
        Assert.Equal("VM image", file.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-size\t1700000000\t/home/file")]
    [InlineData("1024\tnot-a-date\t/home/file")]
    [InlineData("1024\t1700000000\t")]
    [InlineData("1024\t1700000000")]
    public void RejectsMalformedFindOutput(string line)
    {
        Assert.False(LargeFileScanner.TryParseFindLine(line, out _));
    }

    [Theory]
    [InlineData("/home/u/.local/share/libvirt/images/win.qcow2", "VM image")]
    [InlineData("/home/u/Android/Sdk/.android/avd/pixel.avd/userdata.img", "Android AVD")]
    [InlineData("/usr/share/ollama/.ollama/models/blobs/sha256-1", "Model cache")]
    [InlineData("/var/cache/pacman/pkg/linux.pkg.tar.zst", "Package cache")]
    [InlineData("/home/u/project/.git/objects/pack/pack-1.pack", "Git pack")]
    [InlineData("/home/u/Videos/movie.iso", "Disk image")]
    [InlineData("/home/u/.cache/browser/cache.bin", "Cache file")]
    [InlineData("/home/u/.snapshots/12/snapshot/file.bin", "Snapshot")]
    [InlineData("/home/u/notes.txt", "File")]
    public void ClassifiesFilesByPath(string path, string expected)
    {
        Assert.Equal(expected, LargeFileScanner.Classify(path));
    }
}
