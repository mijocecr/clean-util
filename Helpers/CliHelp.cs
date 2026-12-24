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

            case CliCommand.Config:
                PrintConfig(writer);
                break;

            case CliCommand.Doctor:
                PrintDoctor(writer);
                break;

            case CliCommand.Usage:
                PrintUsage(writer);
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
  config        Show or edit persistent preferences and exclusions
  doctor        Show read-only diagnostics (no cleanup, no password)
  usage         Show where disk space is used (largest directories and files)
  help          Show this help or the help for a command
  version       Print the version

Run 'CLEAN-Util help scan', 'CLEAN-Util clean --help',
'CLEAN-Util config --help', 'CLEAN-Util doctor --help' or
'CLEAN-Util usage --help' for command details.

Common options:
  -h, --help              Show help
  -v, --version           Print the version
  -j, --json              Print a machine-readable JSON report
  -q, --quiet             Hide progress and informational messages
      --no-color          Disable colored output
      --verbose           Show actions and paths in scan output
      --no-sudo           Never ask for sudo; use user paths only
      --no-config         Ignore the saved settings and exclusions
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
  --no-config             Ignore saved settings and exclusions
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
  --no-config             Ignore saved settings and exclusions
  --risk LIST             safe, moderate, advanced or all (default: safe)
  --id LIST               Exact ID, ID prefix or pattern with '*'
  --category LIST         Substring match on the category
  --exclude LIST          Exclude matching IDs or categories
  --min-size SIZE         Ignore items smaller than SIZE
  --limit N               Clean at most N items after sorting by size
""");
    }

    private static void PrintConfig(TextWriter writer)
    {
        writer.WriteLine("""
Usage: CLEAN-Util config [options]

Prints the persistent per-user settings, or edits them. The file lives at
$XDG_CONFIG_HOME/clean-util/settings.json (~/.config/clean-util/settings.json
by default) and is written atomically with mode 0600. Passwords, tokens and
sudo paths are never stored.

Exclusions saved here apply to scan and clean, and add to a per-run --exclude.
Without edit options the command only prints the current values.

Examples:
  CLEAN-Util config
  CLEAN-Util config --json
  CLEAN-Util config --exclude-id pip-cache --exclude-category Browser
  CLEAN-Util config --default-risk moderate
  CLEAN-Util config --large-file-threshold 10GB
  CLEAN-Util config --reset

Options:
  --json                        Print the settings as JSON
  --exclude-id LIST             Persist ID patterns (exact, prefix or '*')
  --exclude-category LIST       Persist category substrings
  --default-risk LEVEL          safe, moderate, advanced or all
  --large-file-threshold SIZE   Default large-file minimum (for example 5GB)
  --reset                       Discard every stored setting

Edit options only apply to the config command. Use --no-config on scan/clean
for a reproducible run that ignores the saved file.
""");
    }

    private static void PrintDoctor(TextWriter writer)
    {
        writer.WriteLine("""
Usage:
  CLEAN-Util doctor [--json]

Show read-only diagnostics useful for support and bug reports. It does not
clean anything, does not ask for a password, and does not measure cache sizes
with du.

Options:
  -j, --json          Print a stable JSON report (suitable for attaching to an issue)
      --no-color      Disable color in the human-readable report
  -q, --quiet         Suppress section headers (keep the report body)
  -h, --help          Show this help

Examples:
  CLEAN-Util doctor
  CLEAN-Util doctor --json
""");
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("""
Usage: CLEAN-Util usage [options]

Read-only disk usage audit. It reports the largest directories on the system
disk (including Btrfs subvolumes such as /home) and the largest individual
files, so you can see what is filling the disk even when there are no cleanup
candidates. Nothing is deleted.

Examples:
  CLEAN-Util usage
  CLEAN-Util usage --limit 40 --min-size 500MB
  CLEAN-Util usage --json
  CLEAN-Util usage --no-sudo

Options:
  --json                  Print the report as JSON
  --quiet                 Hide progress messages
  --no-color              Disable color in the human-readable report
  --no-sudo               Do not ask for sudo
  --min-size SIZE         Ignore directories smaller than SIZE (default: 100MB)
  --limit N               Show at most N directories (default: 25)
""");
    }
}
