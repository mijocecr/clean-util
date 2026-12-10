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
}
