using System;
using System.IO;

namespace CLEAN_Util.Helpers;

/// <summary>Help text for the command-line interface.</summary>
public static class CliHelp
{
    public static void Print(TextWriter writer, CliCommand? topic)
    {
        switch (topic)
        {
            case CliCommand.Scan:
                PrintScan(writer);
                break;

            case CliCommand.Clean:
                PrintClean(writer);
                break;

            default:
                PrintGeneral(writer);
                break;
        }
    }

    private static void PrintGeneral(TextWriter writer)
    {
        writer.WriteLine("""
CLEAN-Util - system cleanup for Linux

Usage:
  CLEAN-Util [command] [options]

Commands:
  scan          Scan the system and list cleanup candidates (default)
  clean         Clean selected candidates after confirmation
  help          Show this help or the help for a command
  version       Print the version

Run 'CLEAN-Util help scan' or 'CLEAN-Util clean --help' for command details.

Common options:
  -h, --help              Show help
  -v, --version           Print the version
  -j, --json              Print a machine-readable JSON report
  -q, --quiet             Hide progress and informational messages
      --no-color          Disable colored output
      --verbose           Show actions and paths in scan output
      --no-sudo           Never ask for sudo; use user paths only
      --min-size SIZE     Ignore items smaller than SIZE (for example 500MB)
  -r, --risk LIST         Comma-separated risks: safe, moderate, advanced, all
      --id LIST           Only IDs that match exactly, by prefix or with '*'
      --category LIST     Only categories containing any of the values
      --exclude LIST      Exclude matching IDs or categories
      --limit N           Keep at most N items after sorting by size

Clean options:
  -n, --dry-run           Show the exact plan without running it
  -y, --yes               Explicitly skip the interactive confirmation

Legacy options:
  --scan                  Same as 'scan'
  --dry-run               For scan, show the captured action for every item
  --clean-safe            Same as 'clean' with the default safe risk level

Exit codes:
  0 success   1 runtime failure   2 invalid usage   3 cancelled   130 interrupted
""");
    }

    private static void PrintScan(TextWriter writer)
    {
        writer.WriteLine("""
Usage: CLEAN-Util scan [options]

Read-only scan. It prints the size, risk, ID, target and details of every
candidate. With --dry-run or --verbose it also prints the exact command and
paths that would be used by a cleanup.

By default the scan asks for sudo when a terminal is available, so system
caches can be measured. Use --no-sudo to skip that prompt and scan user paths
only. The scan never changes the system.

Examples:
  CLEAN-Util scan
  CLEAN-Util scan --json
  CLEAN-Util scan --risk safe --min-size 100MB
  CLEAN-Util scan --category browser --verbose
  CLEAN-Util scan --id 'podman-*' --json
  CLEAN-Util scan --no-sudo

Options:
  --dry-run, --verbose    Show the captured action for every item
  --json                  Print the report as JSON
  --quiet                 Hide progress messages
  --no-sudo               Do not ask for sudo
  --risk LIST             safe, moderate, advanced or all (default: all)
  --id LIST               Exact ID, ID prefix or pattern with '*'
  --category LIST         Substring match on the category
  --exclude LIST          Exclude matching IDs or categories
  --min-size SIZE         Ignore items smaller than SIZE
  --limit N               Show at most N items after sorting by size
""");
    }

    private static void PrintClean(TextWriter writer)
    {
        writer.WriteLine("""
Usage: CLEAN-Util clean [options]

Selects candidates, prints the exact commands and paths, and only runs them
after explicit confirmation. The default risk level is safe; moderate and
advanced items require --risk to be requested explicitly.

When stdin is not a terminal, pass --yes or set CLEAN_UTIL_CONFIRM=1 to
confirm. --dry-run prints the same plan without running anything.

Examples:
  CLEAN-Util clean
  CLEAN-Util clean --dry-run
  CLEAN-Util clean --risk safe --yes
  CLEAN-Util clean --id pip-cache --yes --json
  CLEAN-Util clean --category "Development" --min-size 1GB
  CLEAN-Util clean --no-sudo --risk safe

Options:
  -n, --dry-run           Show the exact plan without running it
  -y, --yes               Skip the interactive confirmation
  --json                  Print the result as JSON
  --quiet                 Hide progress messages (the plan is still printed)
  --no-sudo               Clean user paths only; never ask for sudo
  --risk LIST             safe, moderate, advanced or all (default: safe)
  --id LIST               Exact ID, ID prefix or pattern with '*'
  --category LIST         Substring match on the category
  --exclude LIST          Exclude matching IDs or categories
  --min-size SIZE         Ignore items smaller than SIZE
  --limit N               Clean at most N items after sorting by size
""");
    }
}
