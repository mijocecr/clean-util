using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Runs Flatpak discovery against a fake CLI in an isolated HOME. Pinned and
/// still-used runtimes must stay out of the result, and discovery must never
/// invoke a destructive uninstall command.
/// </summary>
public class FlatpakIntegrationTests
{
    [Fact]
    public async Task SelectsOnlyUnusedUnpinnedUserRuntimes()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        Directory.CreateDirectory(Path.Combine(sandbox.Home, ".local", "share", "flatpak"));

        sandbox.AddExecutable(
            "flatpak",
            """
            case "$*" in
              *"list --user --runtime"*)
                printf '%s\t%s\n' "org.gnome.Platform/x86_64/46" "1.0 GB"
                printf '%s\t%s\n' "org.kde.Platform/x86_64/6.7" "2.0 GB"
                printf '%s\t%s\n' "org.freedesktop.Platform/x86_64/24.08" "3.0 GB"
                ;;
              *"list --user --app"*)
                printf '%s\n' "org.kde.Platform/x86_64/6.7"
                ;;
              *"pin --user"*)
                printf '  %s\n' "runtime/org.freedesktop.Platform/x86_64/24.08"
                ;;
              *"info --user"*)
                exit 1
                ;;
              *)
                exit 1
                ;;
            esac
            """);

        var results = await FlatpakService.ListUnusedRuntimesAsync(
            canUseRoot: false, new Progress<string>(), CancellationToken.None);

        var entry = Assert.Single(results);
        Assert.Equal("user", entry.Installation);
        Assert.Equal(["org.gnome.Platform/x86_64/46"], entry.Runtimes);
        Assert.Equal(1_000_000_000, entry.EstimatedBytes);
        Assert.Equal(
            "flatpak uninstall --unused --assumeyes --noninteractive --user",
            entry.UninstallCommand);

        string log = sandbox.ReadLog();
        Assert.Contains("list --user --runtime", log);
        Assert.Contains("pin --user", log);
        Assert.DoesNotContain("--system", log);
        Assert.DoesNotContain("uninstall", log);
    }

    [Fact]
    public async Task SkipsTheSystemInstallationInUserOnlyMode()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        Directory.CreateDirectory(Path.Combine(sandbox.Home, ".local", "share", "flatpak"));

        sandbox.AddExecutable(
            "flatpak",
            """
            printf '%s\n' "fake flatpak should not be needed for the system installation"
            """);

        var results = await FlatpakService.ListUnusedRuntimesAsync(
            canUseRoot: false, new Progress<string>(), CancellationToken.None);

        Assert.Empty(results);
        Assert.DoesNotContain(
            sandbox.CommandLog,
            line => line.Contains("--system", StringComparison.Ordinal));
    }
}
