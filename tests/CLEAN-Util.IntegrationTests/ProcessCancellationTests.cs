using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Long-running scans must stop their child process tree when the user cancels,
/// instead of leaving orphaned `du`/`find` processes behind.
/// </summary>
public class ProcessCancellationTests
{
    [Fact]
    public async Task CancellingAScanKillsItsChildProcess()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        string pidFile = Path.Combine(sandbox.Root, "child.pid");
        string script = $"echo $$ > '{pidFile}'; exec sleep 30";

        using var cancellation = new CancellationTokenSource();
        var run = ProcessRunner.RunAsync(
            "/bin/bash",
            ["-c", script],
            TimeSpan.FromSeconds(30),
            cancellation.Token);

        for (int attempt = 0; attempt < 100 && !File.Exists(pidFile); attempt++)
        {
            await Task.Delay(20);
        }

        Assert.True(File.Exists(pidFile), "The child process did not start in time.");
        int pid = int.Parse(File.ReadAllText(pidFile).Trim());

        cancellation.Cancel();
        var result = await run;

        Assert.True(result.Cancelled);
        Assert.False(Directory.Exists($"/proc/{pid}"),
            $"Child process {pid} survived cancellation.");
    }
}
