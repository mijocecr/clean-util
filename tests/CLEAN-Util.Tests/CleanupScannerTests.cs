using System;
using System.IO;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class CleanupScannerTests
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Fact]
    public void ShortensTheHomeDirectoryToTilde()
    {
        Assert.Equal("~", CleanupScanner.DisplayPath(Home));
    }

    [Fact]
    public void ShortensPathsBelowHome()
    {
        string path = Path.Combine(Home, ".cache", "pip");
        Assert.Equal("~/.cache/pip", CleanupScanner.DisplayPath(path));
    }

    [Fact]
    public void KeepsSystemPathsUnchanged()
    {
        Assert.Equal("/var/cache/pacman/pkg", CleanupScanner.DisplayPath("/var/cache/pacman/pkg"));
    }

    [Fact]
    public void DoesNotShortenASiblingWithTheSamePrefix()
    {
        string sibling = Home + "-other/file";
        Assert.Equal(sibling, CleanupScanner.DisplayPath(sibling));
    }
}
