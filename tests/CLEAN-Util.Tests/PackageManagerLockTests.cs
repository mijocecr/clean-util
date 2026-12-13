using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class PackageManagerLockTests
{
    [Fact]
    public async Task DetectsPacmanDatabaseMarker()
    {
        var probe = new FakeProbe();
        probe.Files.Add("/var/lib/pacman/db.lck");

        var status = await PackageManagerLock.CheckAsync("pacman", probe);

        Assert.True(status.IsBusy);
        Assert.Equal(PackageManagerLockState.Busy, status.State);
        Assert.Contains("/var/lib/pacman/db.lck", status.Reason);
    }

    [Fact]
    public async Task DetectsAdvisoryLockAndReportsItsPid()
    {
        var probe = new FakeProbe();
        probe.Locks["/var/lib/dpkg/lock-frontend"] = 4242;

        var status = await PackageManagerLock.CheckAsync("apt", probe);

        Assert.True(status.IsBusy);
        Assert.Contains("4242", status.Reason);
        Assert.Contains("/var/lib/dpkg/lock-frontend", status.Reason);
    }

    [Fact]
    public async Task DetectsTruncatedProcessName()
    {
        var probe = new FakeProbe();
        probe.Processes.Add(new LockProcess(777, "unattended-upgr", []));

        var status = await PackageManagerLock.CheckAsync("apt", probe);

        Assert.True(status.IsBusy);
        Assert.Contains("777", status.Reason);
    }

    [Fact]
    public async Task DetectsManagerInvokedThroughAnInterpreter()
    {
        var probe = new FakeProbe();
        probe.Processes.Add(new LockProcess(
            888,
            "python3",
            ["/usr/bin/python3", "/usr/bin/dnf", "-y", "upgrade"]));

        var status = await PackageManagerLock.CheckAsync("dnf", probe);

        Assert.True(status.IsBusy);
        Assert.Contains("888", status.Reason);
    }

    [Fact]
    public async Task IgnoresItsOwnCommandLineArguments()
    {
        var probe = new FakeProbe();
        probe.Processes.Add(new LockProcess(
            Environment.ProcessId,
            "CLEAN-Util",
            ["CLEAN-Util", "clean", "--exclude", "apt"]));

        var status = await PackageManagerLock.CheckAsync("apt", probe);

        Assert.Equal(PackageManagerLockState.Free, status.State);
    }

    [Fact]
    public async Task ReturnsFreeWhenNoMarkerLockOrProcessIsPresent()
    {
        var probe = new FakeProbe();

        var status = await PackageManagerLock.CheckAsync("pacman", probe);

        Assert.Equal(PackageManagerLockState.Free, status.State);
        Assert.Null(status.Reason);
    }

    [Fact]
    public async Task UnknownManagerIsReportedWithoutThrowing()
    {
        var probe = new FakeProbe();

        var status = await PackageManagerLock.CheckAsync("not-a-manager", probe);

        Assert.True(status.IsUnknown);
    }

    [Fact]
    public async Task RealProbeDetectsAnAdvisoryFileLock()
    {
        if (!OperatingSystem.IsLinux()
            || !File.Exists("/proc/locks")
            || !CommandLocator.Exists("stat"))
        {
            return;
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "clean-util-flock-" + Guid.NewGuid().ToString("N") + ".lock");

        File.WriteAllText(path, string.Empty);

        try
        {
            var probe = new PackageManagerLock.SystemPackageManagerLockProbe();

            Assert.Null(await probe.GetLockHolderAsync(path, CancellationToken.None));

            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            var holder = await probe.GetLockHolderAsync(path, CancellationToken.None);

            Assert.NotNull(holder);
            Assert.Equal(Environment.ProcessId, holder!.Pid);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EveryPackageCacheManagerHasALockProbe()
    {
        foreach (string manager in PackageManagerCatalog.DetectionOrder)
        {
            if (PackageManagerCatalog.GetCacheDefinition(manager) is null)
            {
                continue;
            }

            Assert.NotNull(PackageManagerCatalog.GetLockDefinition(manager));
        }
    }

    [Fact]
    public async Task BusyPackageManagerSkipsTheCommandAndKeepsTheEstimate()
    {
        string temporary = CreateTemporaryDirectory();

        try
        {
            string marker = Path.Combine(temporary, "executed");
            var action = new CommandAction(
                $"touch {ShellHelper.Quote(marker)}",
                asRoot: false,
                measurementPaths: [temporary],
                description: "test command");

            var item = PackageItem(
                temporary,
                estimatedBytes: 123,
                packageManager: "pacman",
                action: action);

            var probe = new FakeProbe();
            probe.Files.Add("/var/lib/pacman/db.lck");

            var result = await CleanupExecutor.ExecuteAsync(
                item, new Progress<string>(), CancellationToken.None, probe);

            Assert.True(result.Skipped);
            Assert.False(result.Success);
            Assert.Equal(123, result.RemainingBytes);
            Assert.False(File.Exists(marker));
            Assert.Contains("pacman", result.Message);
            Assert.Equal("Package manager busy", item.Status);
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public async Task FreePackageManagerRunsTheAction()
    {
        string temporary = CreateTemporaryDirectory();

        try
        {
            string victim = Path.Combine(temporary, "cache-entry");
            File.WriteAllText(victim, "data");

            var item = PackageItem(
                temporary,
                estimatedBytes: 4,
                packageManager: "pacman",
                action: new DeleteContentsAction(
                    [temporary], asRoot: false, "clear test cache"));

            var result = await CleanupExecutor.ExecuteAsync(
                item, new Progress<string>(), CancellationToken.None, new FakeProbe());

            Assert.False(result.Skipped);
            Assert.True(result.Success);
            Assert.False(File.Exists(victim));
            Assert.Null(item.Status);
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    private static ScanItem PackageItem(
        string target,
        long estimatedBytes,
        string packageManager,
        CleanupAction action)
    {
        return new ScanItem
        {
            Id = $"pkg-cache-{packageManager}",
            Category = $"Package cache ({packageManager})",
            TargetPathOrCommand = target,
            EstimatedBytes = estimatedBytes,
            Risk = RiskLevel.Moderate,
            Details = "test",
            RequiresRoot = false,
            PackageManager = packageManager,
            Action = action
        };
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "clean-util-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeProbe : IPackageManagerLockProbe
    {
        public HashSet<string> Files { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> Locks { get; } = new(StringComparer.Ordinal);

        public List<LockProcess> Processes { get; } = [];

        public bool FileExists(string path) => Files.Contains(path);

        public Task<LockHolder?> GetLockHolderAsync(
            string path,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(
                Locks.TryGetValue(path, out int pid)
                    ? new LockHolder(pid)
                    : null);
        }

        public IReadOnlyList<LockProcess> GetProcesses() => Processes;
    }
}
