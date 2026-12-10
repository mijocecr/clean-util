using System;
using System.Threading.Tasks;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Command-line entry point. It shares the same engines as the GUI; for now it
/// only exposes the interface that later stages will implement.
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
            case "--clean-safe":
            case "--dry-run":
                Console.WriteLine($"{command} is not implemented yet.");
                break;

            default:
                Console.Error.WriteLine($"Unknown option: {command}");
                PrintHelp();
                Environment.ExitCode = 2;
                break;
        }

        return Task.CompletedTask;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
CLEAN-Util - system cleanup for Linux

Usage:
  CLEAN-Util                 Launch the graphical interface
  CLEAN-Util --scan          Scan the system and list cleanup candidates
  CLEAN-Util --clean-safe    Clean only safe items
  CLEAN-Util --dry-run       Preview without deleting anything
  CLEAN-Util --version       Print the version
  CLEAN-Util --help          Show this help
""");
    }
}
