using System.Collections.Generic;
using System.Linq;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class FlatpakServiceTests
{
    [Fact]
    public void SelectsRuntimesThatNoApplicationUses()
    {
        string[] runtimes =
        [
            "org.gnome.Platform/x86_64/46\t1.2 GB",
            "org.freedesktop.Platform/x86_64/24.08\t800 MB",
            "org.kde.Platform/x86_64/6.7\t700 MB"
        ];
        string[] used =
        [
            "org.gnome.Platform/x86_64/46",
            "org.freedesktop.Platform"
        ];

        var unused = FlatpakService.SelectUnusedRuntimes(runtimes, used, out long bytes);

        Assert.Equal(["org.kde.Platform/x86_64/6.7"], unused);
        Assert.Equal(700_000_000, bytes);
    }

    [Fact]
    public void IgnoresMalformedAndUnsafeRuntimeRefs()
    {
        string[] runtimes =
        [
            "",
            "no-slash\t1 GB",
            "../../etc\t2 GB",
            "org.gnome.Platform/x86_64/46\tnot-a-size"
        ];

        var unused = FlatpakService.SelectUnusedRuntimes(runtimes, [], out long bytes);

        Assert.Equal(["org.gnome.Platform/x86_64/46"], unused);
        Assert.Equal(0, bytes);
    }

    [Theory]
    [InlineData("org.gnome.Platform/x86_64/46", "org.gnome.Platform/x86_64/46", true)]
    [InlineData("org.gnome.Platform/x86_64/46", "org.gnome.Platform", true)]
    [InlineData("org.gnome.Platform/x86_64/46", "org.kde.Platform", false)]
    [InlineData("org.gnome.Platform/x86_64/46", "", false)]
    public void MatchesFullAndShortRuntimeReferences(
        string reference, string used, bool expected)
    {
        Assert.Equal(
            expected,
            FlatpakService.IsRuntimeUsed(reference, new List<string> { used }));
    }

    [Theory]
    [InlineData("org.gnome.Platform/x86_64/46", true)]
    [InlineData("org.gnome.Platform", false)]
    [InlineData("../etc/passwd", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("org.gnome.Platform/../../etc", false)]
    [InlineData("org.gnome.Platform/x86_64/46;rm -rf /", false)]
    public void ValidatesRuntimeReferences(string reference, bool expected)
    {
        Assert.Equal(expected, FlatpakService.IsSafeFlatpakReference(reference));
    }

    [Fact]
    public void ReadsExtensionReferencesFromFlatpakInfo()
    {
        const string output = """

               Extension: runtime/org.gnome.Platform.Locale/x86_64/51
                   ID: org.gnome.Platform.Locale
               Installed: 94.4 MB

               Extension: runtime/org.freedesktop.Platform.GL.default/x86_64/26.08
               Extension: runtime/../../etc/passwd
               Extension: app/org.gnome.Calculator/x86_64/stable
               Not an extension: runtime/org.kde.Platform/x86_64/6.7
            """;

        var references = FlatpakService.ParseExtensionReferences(output).ToList();

        Assert.Equal(
            [
                "org.gnome.Platform.Locale/x86_64/51",
                "org.freedesktop.Platform.GL.default/x86_64/26.08"
            ],
            references);
    }

    [Fact]
    public void ExcludesExtensionsOfUsedAndUnusedRuntimesFromBaseRuntimes()
    {
        string[] runtimes =
        [
            "org.gnome.Platform/x86_64/51\t1.1 GB",
            "org.gnome.Platform.Locale/x86_64/51\t94.4 MB",
            "org.freedesktop.Platform.GL.default/x86_64/26.08\t469.9 MB",
            "org.freedesktop.Platform/x86_64/24.08\t691.3 MB",
            "org.freedesktop.Platform.GL.default/x86_64/24.08\t464.6 MB"
        ];
        string[] used =
        [
            "org.gnome.Platform/x86_64/51",
            "org.gnome.Platform.Locale/x86_64/51",
            "org.freedesktop.Platform.GL.default/x86_64/26.08",
            "org.freedesktop.Platform.GL.default/x86_64/24.08"
        ];

        var unused = FlatpakService.SelectUnusedRuntimes(runtimes, used, out long bytes);

        Assert.Equal(["org.freedesktop.Platform/x86_64/24.08"], unused);
        Assert.Equal(691_300_000, bytes);
    }

    [Fact]
    public void ReadsPinnedRuntimePatterns()
    {
        const string output = """

               runtime/org.freedesktop.Platform/x86_64/24.08
               runtime/org.kde.Platform/x86_64/*
               app/org.gnome.Calculator/x86_64/stable
               runtime/../../etc/passwd
            """;

        var patterns = FlatpakService.ParsePinPatterns(output).ToList();

        Assert.Equal(
            [
                "org.freedesktop.Platform/x86_64/24.08",
                "org.kde.Platform/x86_64/*"
            ],
            patterns);
    }

    [Theory]
    [InlineData("org.freedesktop.Platform/x86_64/24.08", "org.freedesktop.Platform/x86_64/24.08", true)]
    [InlineData("org.freedesktop.Platform/x86_64/24.08", "org.freedesktop.Platform/*", true)]
    [InlineData("org.freedesktop.Platform/x86_64/24.08", "org.freedesktop.Platform/x86_64/2*", true)]
    [InlineData("org.freedesktop.Platform/x86_64/24.08", "org.kde.Platform/*", false)]
    public void MatchesPinnedPatterns(string reference, string pattern, bool expected)
    {
        Assert.Equal(expected, FlatpakService.IsPinned(reference, [pattern]));
    }

    [Fact]
    public void ExcludesPinnedRuntimes()
    {
        string[] runtimes = ["org.freedesktop.Platform/x86_64/24.08\t691.3 MB"];
        string[] pinned = ["org.freedesktop.Platform/x86_64/24.08"];

        var unused = FlatpakService.SelectUnusedRuntimes(
            runtimes, [], pinned, out long bytes);

        Assert.Empty(unused);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void BuildsAnExplicitNonInteractiveUninstallCommand()
    {
        var system = new FlatpakUnusedRuntimes(
            "system", true, "/var/lib/flatpak", ["org.kde.Platform/x86_64/6.7"], 1);
        var user = new FlatpakUnusedRuntimes(
            "user", false, "/home/user/.local/share/flatpak", ["org.kde.Platform/x86_64/6.7"], 1);

        Assert.Equal(
            "flatpak uninstall --unused --assumeyes --noninteractive --system",
            system.UninstallCommand);
        Assert.Equal(
            "flatpak uninstall --unused --assumeyes --noninteractive --user",
            user.UninstallCommand);
    }
}
