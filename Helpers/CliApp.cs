using System;
using System.Threading.Tasks;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Command-line entry point. It shares the same helpers and sudo flow as the
/// GUI; for now it only exposes the interface that later stages will implement.
/// </summary>
public static class CliApp
{
    public static Task RunAsync(string[] args)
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
            case "--dry-run":
                // Read-only operations never require root.
                Console.WriteLine($"{command} is not implemented yet.");
                break;

            case "--clean-safe":
                if (!EnsureSudoAccess())
                {
                    break;
                }

                if (!AuthenticateAdmin())
                {
                    break;
                }

                Console.WriteLine($"{command} is not implemented yet.");
                Credenciales.Clear();
                break;

            default:
                Console.Error.WriteLine($"Unknown option: {command}");
                PrintHelp();
                Environment.ExitCode = 2;
                break;
        }

        return Task.CompletedTask;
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

    private static void PrintHelp()
    {
        Console.WriteLine("""
CLEAN-Util - system cleanup for Linux

Usage:
  CLEAN-Util                 Launch the graphical interface
  CLEAN-Util --scan          Scan the system and list cleanup candidates
  CLEAN-Util --clean-safe    Clean only safe items (requires sudo)
  CLEAN-Util --dry-run       Preview without deleting anything
  CLEAN-Util --version       Print the version
  CLEAN-Util --help          Show this help
""");
    }
}
