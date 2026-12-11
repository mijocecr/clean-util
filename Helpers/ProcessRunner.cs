using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CLEAN_Util.Helpers;

/// <summary>Result of a child process started by <see cref="ProcessRunner"/>.</summary>
public sealed record ProcessOutput(
    int ExitCode,
    string Stdout,
    string Stderr,
    bool TimedOut,
    bool Cancelled);

/// <summary>
/// Starts a child process without a shell, streams its output and supports
/// cancellation. Used for long reads such as the large-file search.
/// </summary>
public static class ProcessRunner
{
    public static async Task<ProcessOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Action<string>? onStdout = null,
        Action<string>? onStderr = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            stdout.AppendLine(e.Data);
            onStdout?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            stderr.AppendLine(e.Data);
            onStderr?.Invoke(e.Data);
        };

        if (!process.Start())
        {
            return new ProcessOutput(-1, "", "PROCESS_START_FAILED", false, false);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
        {
            // The child may have closed stdin immediately; this is not fatal.
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            process.WaitForExit();

            return new ProcessOutput(
                -1,
                stdout.ToString(),
                stderr.ToString(),
                timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested,
                cancellationToken.IsCancellationRequested);
        }

        // Drain the asynchronous readers before reading the final buffers.
        process.WaitForExit();
        return new ProcessOutput(process.ExitCode, stdout.ToString(), stderr.ToString(), false, false);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // Best effort: the process may have exited between the checks.
        }
    }
}
