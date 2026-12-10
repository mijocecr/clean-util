using System;
using CLEAN_Util.Models;
using Xunit;

namespace CLEAN_Util.Tests;

public class LargeFileTests
{
    [Fact]
    public void ExposesFileNameContainingFolderAndModifiedLabel()
    {
        var file = new LargeFile
        {
            FullPath = "/var/cache/pacman/pkg/cuda.pkg.tar.zst",
            SizeBytes = 42,
            ModifiedAt = new DateTime(2026, 1, 2, 3, 4, 0),
            Kind = "Package cache"
        };

        Assert.Equal("cuda.pkg.tar.zst", file.FileName);
        Assert.Equal("/var/cache/pacman/pkg", file.DirectoryPath);
        Assert.Equal("2026-01-02 03:04", file.ModifiedLabel);
    }

    [Fact]
    public void RootLevelFileUsesRootAsContainingFolder()
    {
        var file = new LargeFile
        {
            FullPath = "/big.bin",
            SizeBytes = 42,
            ModifiedAt = new DateTime(2026, 1, 2, 3, 4, 0),
            Kind = "Test"
        };

        Assert.Equal("big.bin", file.FileName);
        Assert.Equal("/", file.DirectoryPath);
    }
}
