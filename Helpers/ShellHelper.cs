using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Central command runner. It follows the same contract as the other *-util
/// tools: sudo is the only elevation mechanism, the password travels through
/// stdin, arguments are quoted, and operational failures are returned as codes
/// instead of exceptions.
/// </summary>
public static class ShellHelper
{
    // Timeouts. They can be overridden per call.
    public const int DefaultTimeoutMs = 15_000;
    public const int LongTimeoutMs = 60_000;
    public const int NetworkTimeoutMs = 60_000;

    // Maximum time to validate or renew the sudo credential.
    private const int AuthTimeoutMs = 30_000;

    // Own error codes. Operational exceptions are not thrown.
    public const int ExitOk = 0;
    public const int ExitPasswordIncorrect = 1001;
    public const int ExitAdminPasswordRequired = 1002;
    public const int ExitInvalidPassword = 1003;
    public const int ExitTimeout = 1004;
    public const int ExitStartFailure = 1005;

    private static long _callCount;

    // ---------------------------------------------------------
    // SECURITY HELPERS
    // ---------------------------------------------------------

    /// <summary>Quotes a value so bash treats it as a single literal argument.</summary>
    public static string Quote(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    // Credential patterns that must never appear in logs.
    private static readonly Regex PasswordOptionPattern = new(
        @"(--password[=\s]+)\S+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PasswordAssignmentPattern = new(
        @"(password\s*=\s*)\S+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex UrlPasswordPattern = new(
        @"(://[^/\s:@]+):[^@\s/]+@",
        RegexOptions.Compiled);

    /// <summary>
    /// Replaces passwords with **** before logging a command. This is a safety
    /// net: callers must still avoid passing secrets in argv.
    /// </summary>
    public static string RedactSecrets(string command)
    {
        if (string.IsNullOrEmpty(command))
        {
            return command;
        }

        command = PasswordOptionPattern.Replace(command, "$1****");
        command = PasswordAssignmentPattern.Replace(command, "$1****");
        command = UrlPasswordPattern.Replace(command, "$1:****@");
        return command;
    }

    // Sudo authentication is the fragile phase: two concurrent "sudo -S -v"
    // processes can compete for the timestamp file and fail transiently. Only
    // this phase is serialized; once authenticated, commands can run in parallel.
    private static readonly SemaphoreSlim AuthLock = new(1, 1);

    // ---------------------------------------------------------
    // RUN AS ROOT
    // ---------------------------------------------------------

    public static (int ExitCode, string Stdout, string Stderr) EjecutarComoRoot(string command) =>
        EjecutarComoRoot(command, null, DefaultTimeoutMs);

    public static (int ExitCode, string Stdout, string Stderr) EjecutarComoRoot(string command, int timeoutMs) =>
        EjecutarComoRoot(command, null, timeoutMs);

    public static (int ExitCode, string Stdout, string Stderr) EjecutarComoRootConEntrada(string command, string input) =>
        EjecutarComoRoot(command, input, DefaultTimeoutMs);

    public static (int ExitCode, string Stdout, string Stderr) EjecutarComoRootConEntrada(string command, string input, int timeoutMs) =>
        EjecutarComoRoot(command, input, timeoutMs);

    private static (int ExitCode, string Stdout, string Stderr) EjecutarComoRoot(
        string command, string? commandInput, int timeoutMs)
    {
        var callId = Interlocked.Increment(ref _callCount);
        var stopwatch = Stopwatch.StartNew();

        if (!TryGetPassword(out var password, out var failure))
        {
            DebugConsole.WriteLine($"[SHELL] #{callId} Canceled: {failure.Stderr}");
            return failure;
        }

        var effectiveTimeout = timeoutMs <= 0 ? DefaultTimeoutMs : timeoutMs;
        DebugConsole.WriteLine($"[SHELL] #{callId} -> EjecutarComoRoot('{RedactSecrets(command)}')");

        // 1-2) Authenticate or renew the sudo credential, serialized. The
        //      password is never mixed with the command input.
        var authTimeout = Math.Min(effectiveTimeout, AuthTimeoutMs);
        var authFailure = Authenticate(password, authTimeout, callId);
        if (authFailure.HasValue)
        {
            return authFailure.Value;
        }

        // 3) Run the command. commandInput goes ONLY to the command, never to sudo.
        var result = RunProcess(
            "sudo",
            ["-n", "--", "/bin/bash", "-c", command],
            commandInput,
            effectiveTimeout,
            callId,
            "root command");

        stopwatch.Stop();
        DebugConsole.WriteLine($"[SHELL] #{callId} <- Finished in {stopwatch.ElapsedMilliseconds} ms (ExitCode={result.ExitCode})");
        return result;
    }

    // Returns null when the credential was authenticated; otherwise, the error
    // result that must be returned to the caller.
    private static (int ExitCode, string Stdout, string Stderr)? Authenticate(
        string password, int authTimeout, long callId)
    {
        // Bounded wait so a stuck authentication does not block forever.
        var lockTimeout = Math.Min(authTimeout, 10_000);
        if (!AuthLock.Wait(lockTimeout))
        {
            DebugConsole.WriteLine($"[SHELL] #{callId} TIMEOUT waiting for the sudo authentication turn.");
            return (ExitTimeout, "", "TIMEOUT");
        }

        try
        {
            var auth = RunProcess(
                "sudo",
                ["-S", "-p", "", "-v"],
                password + "\n",
                authTimeout,
                callId,
                "sudo authentication");

            if (auth.ExitCode != 0)
            {
                // A timeout or start failure is not a wrong password.
                if (auth.ExitCode is ExitTimeout or ExitStartFailure)
                {
                    return auth;
                }

                DebugConsole.WriteLine($"[SHELL] #{callId} -> AUTHENTICATION FAILED");
                return (ExitPasswordIncorrect, auth.Stdout, FormatAuthError(auth.Stderr));
            }

            // Confirm the cached credential can be used without a password.
            var cacheCheck = RunProcess(
                "sudo",
                ["-n", "-v"],
                null,
                authTimeout,
                callId,
                "sudo credential check");

            if (cacheCheck.ExitCode != 0)
            {
                if (cacheCheck.ExitCode is ExitTimeout or ExitStartFailure)
                {
                    return cacheCheck;
                }

                DebugConsole.WriteLine($"[SHELL] #{callId} -> SUDO CANNOT USE THE CACHED CREDENTIAL");
                return (ExitPasswordIncorrect, cacheCheck.Stdout, FormatAuthError(cacheCheck.Stderr));
            }

            return null;
        }
        finally
        {
            AuthLock.Release();
        }
    }

    private static bool TryGetPassword(
        out string password,
        out (int ExitCode, string Stdout, string Stderr) failure)
    {
        var raw = Credenciales.AdminPassword;

        if (string.IsNullOrWhiteSpace(raw))
        {
            password = "";
            failure = (ExitAdminPasswordRequired, "", "ADMIN_PASSWORD_REQUIRED");
            return false;
        }

        password = raw.TrimEnd('\r', '\n');
        if (password.Length == 0)
        {
            failure = (ExitAdminPasswordRequired, "", "ADMIN_PASSWORD_REQUIRED");
            return false;
        }

        if (password.IndexOfAny(['\r', '\n']) >= 0)
        {
            failure = (ExitInvalidPassword, "", "INVALID_PASSWORD");
            return false;
        }

        failure = default;
        return true;
    }

    private static string FormatAuthError(string stderr)
    {
        var detail = stderr.Trim();
        return string.IsNullOrWhiteSpace(detail) ? "PASSWORD_INCORRECT" : detail;
    }

    // ---------------------------------------------------------
    // NORMAL EXECUTION (WITHOUT ROOT)
    // ---------------------------------------------------------

    public static (int ExitCode, string Stdout, string Stderr) Ejecutar(string command) =>
        Ejecutar(command, DefaultTimeoutMs);

    public static (int ExitCode, string Stdout, string Stderr) Ejecutar(string command, int timeoutMs)
    {
        var callId = ++_callCount;
        DebugConsole.WriteLine($"[SHELL] #{callId} -> Ejecutar('{RedactSecrets(command)}')");
        return RunProcess(
            "/bin/bash",
            ["-c", command],
            null,
            timeoutMs <= 0 ? DefaultTimeoutMs : timeoutMs,
            callId,
            "command");
    }

    public static Task<string> RunAsync(string command) =>
        RunAsync(command, NetworkTimeoutMs);

    public static async Task<string> RunAsync(string command, int timeoutMs)
    {
        var callId = ++_callCount;
        DebugConsole.WriteLine($"[SHELL] #{callId} -> RunAsync('{RedactSecrets(command)}')");

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        var psi = new ProcessStartInfo
        {
            FileName = "/bin/bash",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);

        Process? process = null;
        try
        {
            process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    stdout.AppendLine(e.Data);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    stderr.AppendLine(e.Data);
                }
            };

            if (!process.Start())
            {
                DebugConsole.WriteLine($"[SHELL] #{callId} ERROR: could not start the process.");
                return stdout.ToString() + stderr.ToString() + "\nPROCESS_START_FAILED";
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            CloseInput(process, callId);

            var effectiveTimeout = timeoutMs <= 0 ? Timeout.Infinite : timeoutMs;
            using var cts = new CancellationTokenSource(effectiveTimeout);

            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                DebugConsole.WriteLine($"[SHELL] #{callId} TIMEOUT after {timeoutMs} ms. Killing process...");
                KillProcess(process, callId);
                return stdout.ToString() + stderr.ToString() + "\nTIMEOUT";
            }

            // Ensure the async readers have flushed.
            process.WaitForExit();
            return stdout.ToString() + stderr.ToString();
        }
        catch (Exception ex)
        {
            DebugConsole.WriteLine($"[SHELL] #{callId} ERROR in RunAsync: {ex.Message}");
            if (process != null)
            {
                KillProcess(process, callId);
            }

            return stdout.ToString() + stderr.ToString() + $"\nPROCESS_ERROR: {ex.Message}";
        }
        finally
        {
            process?.Dispose();
        }
    }

    // ---------------------------------------------------------
    // COMMON ENGINE
    // ---------------------------------------------------------

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(
        string fileName,
        IReadOnlyList<string> arguments,
        string? input,
        int timeoutMs,
        long callId,
        string phase)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        var psi = new ProcessStartInfo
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
            psi.ArgumentList.Add(argument);
        }

        Process? process = null;
        try
        {
            process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    stdout.AppendLine(e.Data);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    stderr.AppendLine(e.Data);
                }
            };

            DebugConsole.WriteLine($"[SHELL] #{callId} Starting {phase}...");
            if (!process.Start())
            {
                DebugConsole.WriteLine($"[SHELL] #{callId} ERROR: could not start {phase}.");
                return (ExitStartFailure, stdout.ToString(), "PROCESS_START_FAILED");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (input != null)
            {
                try
                {
                    process.StandardInput.Write(input);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    DebugConsole.WriteLine($"[SHELL] #{callId} WARNING: the process closed its input before receiving all the data.");
                }
            }

            CloseInput(process, callId);

            var effectiveTimeout = timeoutMs <= 0 ? Timeout.Infinite : timeoutMs;
            DebugConsole.WriteLine($"[SHELL] #{callId} Waiting up to {DescribeTimeout(effectiveTimeout)}...");

            if (!process.WaitForExit(effectiveTimeout))
            {
                DebugConsole.WriteLine($"[SHELL] #{callId} TIMEOUT. Killing process...");
                KillProcess(process, callId);
                return (ExitTimeout, stdout.ToString(), "TIMEOUT");
            }

            // Ensure the async readers have flushed the content.
            process.WaitForExit();

            return (process.ExitCode, stdout.ToString(), stderr.ToString());
        }
        catch (Exception ex)
        {
            DebugConsole.WriteLine($"[SHELL] #{callId} ERROR running {phase}: {ex.Message}");
            if (process != null)
            {
                KillProcess(process, callId);
            }

            return (ExitStartFailure, stdout.ToString(), $"PROCESS_START_FAILED: {ex.Message}");
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void CloseInput(Process process, long callId)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            DebugConsole.WriteLine($"[SHELL] #{callId} WARNING: could not close the process input.");
        }
    }

    private static void KillProcess(Process process, long callId)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            process.Kill(entireProcessTree: true);
            if (process.WaitForExit(5_000))
            {
                process.WaitForExit(); // drain the async readers before returning
            }
        }
        catch (Exception ex)
        {
            DebugConsole.WriteLine($"[SHELL] #{callId} WARNING: could not kill the process: {ex.Message}");
        }
    }

    private static string DescribeTimeout(int timeoutMs) =>
        timeoutMs == Timeout.Infinite ? "always" : $"{timeoutMs} ms";
}
