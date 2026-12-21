using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>Process holder of an advisory file lock.</summary>
internal sealed record LockHolder(int Pid);

/// <summary>Minimal snapshot of one process, used for the fallback check.</summary>
internal sealed record LockProcess(
    int Pid,
    string Name,
    IReadOnlyList<string> Arguments);

/// <summary>
/// Read-only interface so lock detection can be tested without touching the
/// host's real package-manager files or processes.
/// </summary>
internal interface IPackageManagerLockProbe
{
    bool FileExists(string path);

    Task<LockHolder?> GetLockHolderAsync(
        string path,
        CancellationToken cancellationToken);

    IReadOnlyList<LockProcess> GetProcesses();
}

/// <summary>
/// Detects whether a package manager is currently using its database or cache.
/// The check is deliberately read-only: it never creates, removes or locks a
/// package-manager file. It combines three sources, strongest first:
/// <list type="number">
/// <item>marker files that only exist while the manager runs;</item>
/// <item>advisory locks from <c>/proc/locks</c>;</item>
/// <item>running process names for managers without a stable lock path.</item>
/// </list>
/// </summary>
public static class PackageManagerLock
{
    internal static readonly IPackageManagerLockProbe DefaultProbe =
        new SystemPackageManagerLockProbe();

    /// <summary>
    /// Checks one manager. Never throws for an unavailable probe: the result is
    /// <see cref="PackageManagerLockState.Unknown"/> so the caller can show a
    /// warning instead of guessing.
    /// </summary>
    public static Task<PackageManagerLockStatus> CheckAsync(
        string manager,
        CancellationToken cancellationToken = default)
    {
        return CheckAsync(manager, DefaultProbe, cancellationToken);
    }

    internal static async Task<PackageManagerLockStatus> CheckAsync(
        string manager,
        IPackageManagerLockProbe probe,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var definition = PackageManagerCatalog.GetLockDefinition(manager);
        if (definition is null)
        {
            return PackageManagerLockStatus.Unknown(
                manager,
                $"No lock probe is known for '{manager}'.");
        }

        string displayName = PackageManagerCatalog.GetDisplayName(manager);

        try
        {
            foreach (string marker in definition.BusyMarkers)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (probe.FileExists(marker))
                {
                    return PackageManagerLockStatus.Busy(
                        manager,
                        $"{displayName} is running ({marker} exists).");
                }
            }

            foreach (string lockFile in definition.AdvisoryLockFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var holder = await probe
                    .GetLockHolderAsync(lockFile, cancellationToken)
                    .ConfigureAwait(false);

                if (holder is not null)
                {
                    return PackageManagerLockStatus.Busy(
                        manager,
                        holder.Pid > 0
                            ? $"{displayName} lock is held by PID {holder.Pid} ({lockFile})."
                            : $"{displayName} lock is held ({lockFile}).");
                }
            }

            // /proc enumeration reads comm/cmdline for every PID. It can be
            // slow and must never run on a UI or other latency-sensitive thread.
            var processes = await Task.Run(probe.GetProcesses, cancellationToken)
                .ConfigureAwait(false);

            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Ignore this application: its own arguments may contain a
                // manager name (for example --exclude apt) without running it.
                if (process.Pid == Environment.ProcessId)
                {
                    continue;
                }

                if (definition.ProcessNames.Any(name => MatchesProcess(process, name)))
                {
                    return PackageManagerLockStatus.Busy(
                        manager,
                        $"{displayName} is running (PID {process.Pid}: {process.Name}).");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return PackageManagerLockStatus.Unknown(
                manager,
                $"Could not verify the {displayName} lock: {ex.Message}");
        }

        return PackageManagerLockStatus.Free(manager);
    }

    /// <summary>
    /// Checks every manager referenced by the selected items. Each manager is
    /// probed once even when several items share it.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, PackageManagerLockStatus>>
        CheckForItemsAsync(
            IEnumerable<ScanItem> items,
            CancellationToken cancellationToken = default)
    {
        var statuses = new Dictionary<string, PackageManagerLockStatus>(
            StringComparer.Ordinal);

        var managers = items
            .Select(item => item.PackageManager)
            .Where(manager => !string.IsNullOrWhiteSpace(manager))
            .Select(manager => manager!)
            .Distinct(StringComparer.Ordinal);

        foreach (string manager in managers)
        {
            statuses[manager] = await CheckAsync(manager, cancellationToken)
                .ConfigureAwait(false);
        }

        return statuses;
    }

    private static bool MatchesProcess(LockProcess process, string expected)
    {
        if (string.Equals(process.Name, Truncate(expected), StringComparison.Ordinal))
        {
            return true;
        }

        // Some managers are Python scripts (dnf, for example), so the kernel
        // process name is "python3". Inspect the command line as well.
        foreach (string argument in process.Arguments)
        {
            foreach (string token in argument.Split(
                         (char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(Path.GetFileName(token), expected, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Linux truncates /proc/<pid>/comm to 15 characters.
    private static string Truncate(string name) =>
        name.Length <= 15 ? name : name[..15];

    /// <summary>Production probe: marker files, /proc/locks and /proc processes.</summary>
    internal sealed class SystemPackageManagerLockProbe : IPackageManagerLockProbe
    {
        private static readonly Regex DeviceInodePattern = new(
            @"^[0-9a-fA-F]+:[0-9a-fA-F]+:\d+$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public bool FileExists(string path) => File.Exists(path);

        public async Task<LockHolder?> GetLockHolderAsync(
            string path,
            CancellationToken cancellationToken)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // %d is st_dev in decimal and %i is the inode. Use st_dev rather
            // than %t/%T: the latter are the rdev major/minor of device
            // special files and are 0 for regular files.
            var stat = await ProcessRunner.RunAsync(
                "stat",
                ["-Lc", "%d:%i", path],
                TimeSpan.FromSeconds(2),
                cancellationToken).ConfigureAwait(false);

            if (stat.ExitCode != 0 || stat.Cancelled || stat.TimedOut)
            {
                return null;
            }

            string[] statParts = stat.Stdout.Trim().Split(':');
            if (statParts.Length != 2
                || !ulong.TryParse(
                    statParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out ulong device)
                || !long.TryParse(
                    statParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out long inode))
            {
                return null;
            }

            uint major = (uint)(((device >> 8) & 0xfff) | ((device >> 32) & ~0xffful));
            uint minor = (uint)((device & 0xff) | ((device >> 12) & ~0xfful));

            string[] lines;
            try
            {
                lines = await File
                    .ReadAllLinesAsync("/proc/locks", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            foreach (string line in lines)
            {
                string[] tokens = line.Split(
                    (char[]?)null, StringSplitOptions.RemoveEmptyEntries);

                for (int index = 0; index < tokens.Length; index++)
                {
                    if (!DeviceInodePattern.IsMatch(tokens[index]))
                    {
                        continue;
                    }

                    string[] address = tokens[index].Split(':');
                    if (!uint.TryParse(
                            address[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                            out uint lockMajor)
                        || !uint.TryParse(
                            address[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                            out uint lockMinor)
                        || !long.TryParse(
                            address[2], NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out long lockInode))
                    {
                        continue;
                    }

                    if (lockMajor != major || lockMinor != minor || lockInode != inode)
                    {
                        continue;
                    }

                    int pid = 0;
                    if (index > 0)
                    {
                        int.TryParse(
                            tokens[index - 1], NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out pid);
                    }

                    return new LockHolder(pid);
                }
            }

            return null;
        }

        public IReadOnlyList<LockProcess> GetProcesses()
        {
            var processes = new List<LockProcess>();

            try
            {
                foreach (string directory in Directory.EnumerateDirectories("/proc"))
                {
                    if (!int.TryParse(
                            Path.GetFileName(directory), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out int pid))
                    {
                        continue;
                    }

                    string name = ReadAllText(Path.Combine(directory, "comm"))
                        ?.Trim() ?? string.Empty;

                    string? commandLine = ReadAllText(
                        Path.Combine(directory, "cmdline"));

                    IReadOnlyList<string> arguments = commandLine is null
                        ? Array.Empty<string>()
                        : commandLine.Split(
                            '\0', StringSplitOptions.RemoveEmptyEntries);

                    processes.Add(new LockProcess(pid, name, arguments));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Process detection is the fallback; lock files and markers
                // were already checked before this point.
            }

            return processes;
        }

        private static string? ReadAllText(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
