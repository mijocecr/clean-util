using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;
using CLEAN_Util.Services;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Command-line entry point. It shares the same scanners, executor and sudo
/// flow as the GUI, so every action prints the real target before running.
/// </summary>
public static class CliApp
{
    public static async Task RunAsync(string[] args)
    {
        var command = args.Length > 0 ? args[0] : "--help";

        switch (command)
        {
            case "--help":
            case "-h":
                PrintHelp();
                break;

            case "--version":
            case "-v":
                Console.WriteLine("CLEAN-Util 0.1.0");
                break;

            case "--scan":
                await RunScanAsync(dryRun: false);
                break;

            case "--dry-run":
                await RunScanAsync(dryRun: true);
                break;

            case "--clean-safe":
                await RunCleanSafeAsync();
                break;

            default:
                Console.Error.WriteLine($"Unknown option: {command}");
                PrintHelp();
                Environment.ExitCode = 2;
                break;
        }
    }

    private static async Task RunScanAsync(bool dryRun)
    {
        var profile = await OsDetector.GetProfileAsync();
        Console.WriteLine(
            $"System: {profile.PrettyName} | Package manager: " +
            $"{(profile.HasPackageManager ? PackageManagerCatalog.GetDisplayName(profile.PackageManager) : "none")} | " +
            $"Root filesystem: {profile.FilesystemSummary}");

        bool canUseRoot = TryAuthenticateForScan();
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;

        try
        {
            var items = await CleanupScanner.ScanAsync(
                profile, canUseRoot, new ConsoleProgress(), cts.Token);

            Console.WriteLine();

            if (items.Count == 0)
            {
                Console.WriteLine("No cleanup candidates were found.");
                return;
            }

            long total = 0;
            foreach (var item in items.OrderByDescending(item => item.EstimatedBytes))
            {
                total += item.EstimatedBytes;
                Console.WriteLine(
                    $"{ByteFormatter.Format(item.EstimatedBytes),10}  " +
                    $"{RiskLabel(item.Risk),-9}  {item.Category}");
                Console.WriteLine($"            target: {item.TargetPathOrCommand}");
                Console.WriteLine($"            detail: {item.Details}");

                if (dryRun)
                {
                    Console.WriteLine($"            action: {item.Action.Description}");

                    foreach (var command in item.Action.Commands)
                    {
                        Console.WriteLine(
                            $"            run:    {ShellHelper.RedactSecrets(command)}");
                    }

                    foreach (var path in item.Action.PreviewPaths)
                    {
                        Console.WriteLine($"            path:   {path}");
                    }
                }
            }

            Console.WriteLine();
            Console.WriteLine(
                $"{items.Count} candidate(s), {ByteFormatter.Format(total)} recoverable.");
            Console.WriteLine(dryRun
                ? "Dry run: nothing was changed."
                : "Scan is read-only: nothing was changed.");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine();
            Console.WriteLine("Scan cancelled.");
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            Credenciales.Clear();
        }
    }

    private static async Task RunCleanSafeAsync()
    {
        if (!EnsureSudoAccess())
        {
            return;
        }

        if (!AuthenticateAdmin())
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;

        try
        {
            var profile = await OsDetector.GetProfileAsync();
            var scanned = await CleanupScanner.ScanAsync(
                profile, canUseRoot: true, new ConsoleProgress(), cts.Token);

            var safe = scanned.Where(item => item.Risk == RiskLevel.Safe).ToList();
            if (safe.Count == 0)
            {
                Console.WriteLine("No safe cleanup candidates were found.");
                return;
            }

            Console.WriteLine();
            Console.WriteLine("The following safe actions will run:");

            long estimated = 0;
            foreach (var item in safe)
            {
                estimated += item.EstimatedBytes;
                Console.WriteLine(
                    $"  • {item.Category}: {item.TargetPathOrCommand} " +
                    $"({ByteFormatter.Format(item.EstimatedBytes)})");
                Console.WriteLine($"    {item.Action.Description}");

                foreach (var command in item.Action.Commands)
                {
                    Console.WriteLine(
                        $"    run: {ShellHelper.RedactSecrets(command)}");
                }

                foreach (var path in item.Action.PreviewPaths)
                {
                    Console.WriteLine($"    path: {path}");
                }
            }

            Console.WriteLine();
            Console.WriteLine($"Up to {ByteFormatter.Format(estimated)} can be freed.");

            if (!ConfirmCleanup())
            {
                Console.WriteLine("Cleanup cancelled; nothing was changed.");
                return;
            }

            int succeeded = 0;
            int failed = 0;
            long freed = 0;

            foreach (var item in safe)
            {
                cts.Token.ThrowIfCancellationRequested();

                var result = await CleanupExecutor.ExecuteAsync(
                    item, new ConsoleProgress(), cts.Token);

                if (result.Success)
                {
                    succeeded++;
                    freed += result.FreedBytes;
                }
                else
                {
                    failed++;
                }
            }

            Console.WriteLine();
            Console.WriteLine(
                $"Cleanup finished: {succeeded} of {safe.Count} succeeded, " +
                $"{ByteFormatter.Format(freed)} actually freed" +
                (failed > 0 ? $", {failed} failed." : "."));
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine();
            Console.WriteLine("Cleanup cancelled.");
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            Credenciales.Clear();
        }
    }

    private static bool ConfirmCleanup()
    {
        if (Console.IsInputRedirected)
        {
            // A piped stdin cannot prove that a human reviewed the preview.
            return Environment.GetEnvironmentVariable("CLEAN_UTIL_CONFIRM") == "1";
        }

        Console.Write("Type 'yes' to run the real cleanup: ");
        return string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryAuthenticateForScan()
    {
        if (!SudoEnvironment.CurrentUserHasSudo())
        {
            Console.WriteLine("Scanning without administrator privileges.");
            return false;
        }

        if (Console.IsInputRedirected)
        {
            Console.WriteLine(
                "No terminal available for sudo; scanning user paths only. " +
                "Run it from a terminal to include system caches.");
            return false;
        }

        Console.WriteLine(
            "Administrator access lets the scan measure system caches and logs.");
        return AuthenticateAdmin();
    }

    private static bool EnsureSudoAccess()
    {
        if (SudoEnvironment.CurrentUserHasSudo())
        {
            return true;
        }

        Console.WriteLine("Administrator (sudo) privileges are required, but the current user is not allowed to run sudo.");
        Console.WriteLine("CLEAN-Util needs root to clean system paths. Add your user to the sudo group:");
        Console.WriteLine("  Debian/Ubuntu/Mint:   sudo usermod -aG sudo <your-user>");
        Console.WriteLine("  Fedora/RHEL/CentOS:   sudo usermod -aG wheel <your-user>");
        Console.WriteLine("  Arch/Manjaro/CachyOS: sudo usermod -aG wheel <your-user>");
        Console.WriteLine("  openSUSE:             sudo usermod -aG wheel <your-user>");
        Console.WriteLine("Then log out and back in for the change to take effect.");
        return false;
    }

    private static bool AuthenticateAdmin()
    {
        const int maxAttempts = 3;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            Console.Write("Enter administrator password for sudo (ENTER to cancel): ");
            Credenciales.AdminPassword = ReadPassword();

            if (string.IsNullOrWhiteSpace(Credenciales.AdminPassword))
            {
                Credenciales.Clear();
                Console.WriteLine("No password entered; no privileged commands were run.");
                return false;
            }

            var result = ShellHelper.EjecutarComoRoot("true");
            if (result.ExitCode == ShellHelper.ExitOk)
            {
                return true;
            }

            Credenciales.Clear();
            Console.WriteLine(result.ExitCode == ShellHelper.ExitPasswordIncorrect
                ? $"Incorrect password ({attempt} of {maxAttempts})."
                : $"Could not authenticate with sudo: {result.Stderr}");

            if (result.ExitCode != ShellHelper.ExitPasswordIncorrect || attempt == maxAttempts)
            {
                return false;
            }
        }

        return false;
    }

    // Hidden password input.
    private static string ReadPassword()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? "";
        }

        var password = "";
        ConsoleKeyInfo key;

        while ((key = Console.ReadKey(true)).Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace && password.Length > 0)
            {
                password = password[..^1];
                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                password += key.KeyChar;
            }
        }

        Console.WriteLine();
        return password;
    }

    private static string RiskLabel(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => "Safe",
        RiskLevel.Moderate => "Moderate",
        _ => "Sensitive"
    };

    private static void PrintHelp()
    {
        Console.WriteLine("""
CLEAN-Util - system cleanup for Linux

Usage:
  CLEAN-Util                 Launch the graphical interface
  CLEAN-Util --scan          Scan the system and list cleanup candidates
  CLEAN-Util --dry-run       Scan and show the exact action for every candidate
  CLEAN-Util --clean-safe    Clean safe items after a confirmation (requires sudo)
  CLEAN-Util --version       Print the version
  CLEAN-Util --help          Show this help
""");
    }

    /// <summary>Synchronous progress sink so the CLI output keeps its order.</summary>
    private sealed class ConsoleProgress : IProgress<string>
    {
        public void Report(string value) => Console.WriteLine(value);
    }
}
