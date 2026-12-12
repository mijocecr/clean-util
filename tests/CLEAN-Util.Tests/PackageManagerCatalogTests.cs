using System.Linq;
using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class PackageManagerCatalogTests
{
    [Fact]
    public void DetectsImageAndAlpineManagersBeforeGenericOnes()
    {
        var order = PackageManagerCatalog.DetectionOrder.ToList();

        Assert.True(order.IndexOf("rpm-ostree") < order.IndexOf("dnf"));
        Assert.True(order.IndexOf("apk") < order.IndexOf("pacman"));
        Assert.True(order.IndexOf("dnf5") < order.IndexOf("dnf"));
        Assert.True(order.IndexOf("apt") < order.IndexOf("nix"));
        Assert.True(order.IndexOf("pacman") < order.IndexOf("nix"));
    }

    [Theory]
    [InlineData("apk", "/var/cache/apk", "apk cache clean")]
    [InlineData("xbps-install", "/var/cache/xbps", "xbps-remove -O")]
    [InlineData("eopkg", "/var/cache/eopkg", "eopkg clean -y")]
    [InlineData("swupd", "/var/lib/swupd", "swupd clean --all")]
    [InlineData("apt", "/var/cache/apt/archives", "apt-get clean")]
    [InlineData("dnf5", "/var/cache/libdnf5", "dnf5 -y clean packages")]
    [InlineData("dnf", "/var/cache/dnf", "dnf -y clean packages")]
    [InlineData("zypper", "/var/cache/zypp/packages",
        "zypper --non-interactive clean --all")]
    [InlineData("urpmi", "/var/cache/urpmi/rpms", "urpmi --clean")]
    [InlineData("rpm-ostree", "/var/cache/rpm-ostree", "rpm-ostree cleanup -m")]
    public void ProvidesCachePathsAndCommands(string manager, string path, string command)
    {
        var definition = PackageManagerCatalog.GetCacheDefinition(manager);

        Assert.NotNull(definition);
        Assert.Contains(path, definition.CachePaths);
        Assert.Equal(command, definition.CacheCommand);
    }

    [Fact]
    public void UsesPaccacheOnlyWhenItIsInstalled()
    {
        var withoutPaccache = PackageManagerCatalog.GetCacheDefinition("pacman");
        var withPaccache = PackageManagerCatalog.GetCacheDefinition("pacman", paccacheAvailable: true);

        Assert.Equal("pacman -Sc --noconfirm", withoutPaccache?.CacheCommand);
        Assert.Equal("paccache -r", withPaccache?.CacheCommand);
    }

    [Fact]
    public void PortageUsesADeleteActionAndNixHasNoPackageCache()
    {
        var portage = PackageManagerCatalog.GetCacheDefinition("emerge");
        Assert.NotNull(portage);
        Assert.Null(portage.CacheCommand);
        Assert.Equal("/var/cache/distfiles", portage.CachePaths.Single());

        Assert.Null(PackageManagerCatalog.GetCacheDefinition("nix"));
    }

    [Theory]
    [InlineData("nix", "Nix")]
    [InlineData("apk", "apk")]
    [InlineData("emerge", "Portage")]
    [InlineData("unknown", "unknown")]
    public void ProvidesFriendlyNames(string manager, string expected)
    {
        Assert.Equal(expected, PackageManagerCatalog.GetDisplayName(manager));
    }
}
