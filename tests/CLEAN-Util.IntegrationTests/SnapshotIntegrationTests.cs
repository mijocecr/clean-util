using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Snapshot deletion must use the exact Snapper/Btrfs command and reject any
/// path outside a `.snapshots/<number>/snapshot` subvolume. Active and default
/// Snapper snapshots are filtered before the user can select them.
/// </summary>
public class SnapshotIntegrationTests
{
    [Fact]
    public async Task DeletesASnapperSnapshotThroughSnapper()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        sandbox.AddFakeSudo();
        sandbox.AddExecutable("snapper", "printf 'deleted\\n'");
        Credenciales.AdminPassword = "test-password";

        var snapshot = Snapshot(
            Path.Combine(sandbox.Root, ".snapshots", "42", "snapshot"),
            SnapshotBackend.Snapper,
            config: "root",
            number: 42);

        var result = await SnapshotService.DeleteAsync(
            snapshot, new Progress<string>(), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Contains("snapper --config root delete --sync 42", sandbox.ReadLog());
    }

    [Fact]
    public async Task DeletesANativeSnapshotThroughBtrfs()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        sandbox.AddFakeSudo();
        sandbox.AddExecutable("btrfs", "printf 'deleted\\n'");
        Credenciales.AdminPassword = "test-password";

        string path = Path.Combine(sandbox.Root, ".snapshots", "7", "snapshot");
        Directory.CreateDirectory(path);

        var result = await SnapshotService.DeleteAsync(
            Snapshot(path, SnapshotBackend.Btrfs),
            new Progress<string>(),
            CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Contains(
            $"btrfs subvolume delete -- {path}",
            sandbox.ReadLog());
    }

    [Fact]
    public async Task RefusesToDeleteAPathOutsideTheSnapshotsLayout()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        sandbox.AddFakeSudo();
        sandbox.AddExecutable("btrfs", "printf 'should not run\\n'");
        Credenciales.AdminPassword = "test-password";

        var outsideLayout = await SnapshotService.DeleteAsync(
            Snapshot(Path.Combine(sandbox.Root, "ordinary-directory"), SnapshotBackend.Btrfs),
            new Progress<string>(),
            CancellationToken.None);

        var liveSubvolume = await SnapshotService.DeleteAsync(
            Snapshot(Path.Combine(sandbox.Root, "@data"), SnapshotBackend.Btrfs),
            new Progress<string>(),
            CancellationToken.None);

        Assert.False(outsideLayout.Success);
        Assert.Contains(
            "unsafe snapshot path", outsideLayout.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(liveSubvolume.Success);
        Assert.Contains(
            "unsafe snapshot path", liveSubvolume.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            sandbox.CommandLog,
            line => line.Contains("btrfs subvolume delete", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("yes", "no", true)]
    [InlineData("YES", "no", true)]
    [InlineData("no", "yes", true)]
    [InlineData("no", "no", false)]
    [InlineData("", "", false)]
    public void ActiveOrDefaultSnapshotsAreNeverEligible(
        string active,
        string isDefault,
        bool expected)
    {
        Assert.Equal(expected, SnapshotService.IsActiveOrDefaultSnapshot(active, isDefault));
    }

    private static BtrfsSnapshot Snapshot(
        string path,
        SnapshotBackend backend,
        string? config = null,
        int? number = null) => new()
    {
        SnapshotPath = path,
        SubvolumePath = "/",
        CreatedAt = DateTime.UtcNow,
        Details = "integration test",
        Backend = backend,
        SnapperConfig = config,
        SnapperNumber = number
    };
}
