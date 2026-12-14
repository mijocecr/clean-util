using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Destructive-action tests run against real temporary directories. They
/// verify that the executor removes only entries inside the selected cache and
/// refuses paths that could damage the session.
/// </summary>
public class DeleteContentsIntegrationTests
{
    [Fact]
    public async Task ClearsHiddenAndNestedEntriesButKeepsTheDirectory()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string cache = Path.Combine(sandbox.Home, ".cache", "thumbnails");
        Directory.CreateDirectory(Path.Combine(cache, "nested"));
        File.WriteAllText(Path.Combine(cache, ".hidden"), "hidden");
        File.WriteAllText(Path.Combine(cache, "visible.bin"), "visible");
        File.WriteAllText(Path.Combine(cache, "nested", "child"), "child");

        var action = new DeleteContentsAction([cache], asRoot: false, "clear thumbnails");

        var result = await action.ExecuteAsync(new Progress<string>(), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(Directory.Exists(cache));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
    }

    [Fact]
    public async Task DeletesASymlinkWithoutTouchingItsTarget()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string cache = Path.Combine(sandbox.Home, ".cache", "cache");
        string outside = Path.Combine(sandbox.Root, "outside");
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(outside);
        string keep = Path.Combine(outside, "keep.txt");
        File.WriteAllText(keep, "do not delete");

        string link = Path.Combine(cache, "linked-directory");
        File.CreateSymbolicLink(link, outside);

        var action = new DeleteContentsAction([cache], asRoot: false, "clear cache");

        var result = await action.ExecuteAsync(new Progress<string>(), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.False(Directory.Exists(link));
        Assert.False(File.Exists(link));
        Assert.True(File.Exists(keep));
    }

    [Fact]
    public async Task RefusesTheUserHomeEvenWhenItIsTheSelectedTarget()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string sentinel = Path.Combine(sandbox.Home, "important.txt");
        File.WriteAllText(sentinel, "keep me");

        var action = new DeleteContentsAction([sandbox.Home], asRoot: false, "unsafe target");

        var result = await action.ExecuteAsync(new Progress<string>(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("unsafe path", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public async Task CancellationBeforeExecutionLeavesEveryFileInPlace()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string cache = Path.Combine(sandbox.Home, ".cache", "pip");
        Directory.CreateDirectory(cache);
        string victim = Path.Combine(cache, "wheel.whl");
        File.WriteAllText(victim, "download");

        var action = new DeleteContentsAction([cache], asRoot: false, "clear pip");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => action.ExecuteAsync(new Progress<string>(), cancellation.Token));

        Assert.True(File.Exists(victim));
    }

    [Fact]
    public void RejectsRelativeAndSystemPaths()
    {
        Assert.False(DeleteContentsAction.IsSafeDirectory("relative/cache"));
        Assert.False(DeleteContentsAction.IsSafeDirectory("/"));
        Assert.False(DeleteContentsAction.IsSafeDirectory("/proc"));
        Assert.False(DeleteContentsAction.IsSafeDirectory(""));
        Assert.True(DeleteContentsAction.IsSafeDirectory("/home/user/.cache/thumbnails"));
    }
}
