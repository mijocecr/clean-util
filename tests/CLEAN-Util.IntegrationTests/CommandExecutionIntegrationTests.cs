using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Verifies that the executor runs the exact command captured during the scan
/// and keeps processing independent items after one of them fails.
/// </summary>
public class CommandExecutionIntegrationTests
{
    [Fact]
    public async Task RunsTheExactCommandCapturedByTheScan()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        sandbox.AddExecutable(
            "cleanup-fake",
            """
            printf 'ran\n'
            """);

        string command = "cleanup-fake 'argument with spaces'";
        var action = new CommandAction(
            command,
            asRoot: false,
            measurementPaths: [],
            description: "test command");

        var result = await action.ExecuteAsync(new Progress<string>(), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal([command], action.Commands);
        Assert.Contains("cleanup-fake argument with spaces", sandbox.ReadLog());
    }

    [Fact]
    public async Task AVerifiedFailureDoesNotPreventTheNextItemFromRunning()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string cache = Path.Combine(sandbox.Home, ".cache", "yay");
        Directory.CreateDirectory(cache);
        string victim = Path.Combine(cache, "package.pkg.tar.zst");
        File.WriteAllText(victim, "cached");

        var failing = Item(
            "failure",
            new CommandAction("false", false, [], "always fails"));
        var succeeding = Item(
            "success",
            new DeleteContentsAction([cache], asRoot: false, "clear cache"));

        var progress = new Progress<string>();
        var first = await CleanupExecutor.ExecuteAsync(failing, progress, CancellationToken.None);
        var second = await CleanupExecutor.ExecuteAsync(succeeding, progress, CancellationToken.None);

        Assert.False(first.Success);
        Assert.True(second.Success, second.Message);
        Assert.False(File.Exists(victim));
    }

    [Fact]
    public async Task ARootActionNeverRunsWithoutAnAdminPassword()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string marker = Path.Combine(sandbox.Root, "root-action-ran");
        var action = new CommandAction(
            $"touch {ShellHelper.Quote(marker)}",
            asRoot: true,
            measurementPaths: [],
            description: "root action");

        Credenciales.Clear();
        var result = await action.ExecuteAsync(new Progress<string>(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(File.Exists(marker));
    }

    private static ScanItem Item(string id, CleanupAction action) => new()
    {
        Id = id,
        Category = "test",
        TargetPathOrCommand = "test",
        EstimatedBytes = 0,
        Risk = RiskLevel.Safe,
        Details = "integration test",
        RequiresRoot = false,
        Action = action
    };
}
