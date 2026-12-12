using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;

namespace CLEAN_Util.Services;

/// <summary>
/// Read-only large-file search. It uses `find` so the scan is fast and can be
/// cancelled; with sudo it covers the whole root filesystem, otherwise it
/// falls back to the user's home and common cache directories.
/// </summary>
public static class LargeFileScanner
{
    private const long ScanFloorBytes = 1024L * 1024 * 1024;
    private const int MaxResults = 500;

    public static async Task<List<LargeFile>> ScanAsync(
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var files = new List<LargeFile>();
        bool useRoot = canUseRoot && await HasRootAccessAsync(cancellationToken);

        if (useRoot)
        {
            var roots = await RootRootsAsync(cancellationToken);
            progress.Report(
                $"[INFO] Searching {roots.Count} local mount point(s) for files ≥ 1 GB...");

            await RunFindAsync(
                "sudo",
                RootArguments(BuildFindCommand(roots, ScanFloorBytes)),
                files, progress, cancellationToken);
        }
        else
        {
            var roots = UserRoots();
            progress.Report("[INFO] Searching user paths for files ≥ 1 GB...");
            await RunFindAsync("/bin/bash", ["-c", BuildFindCommand(roots, ScanFloorBytes)],
                files, progress, cancellationToken);
        }

        var ordered = files
            .GroupBy(file => file.FullPath, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(file => file.SizeBytes)
            .Take(MaxResults)
            .ToList();

        progress.Report(
            $"[INFO] Large files: {ordered.Count} files ≥ 1 GB " +
            $"({ByteFormatter.Format(ordered.Sum(file => file.SizeBytes))}).");

        return ordered;
    }

    private static async Task<bool> HasRootAccessAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await Task.Run(
                () => ShellHelper.EjecutarComoRoot("true", 30_000),
                cancellationToken);

            return result.ExitCode == ShellHelper.ExitOk;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task RunFindAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        List<LargeFile> files,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var parsed = 0;

        ProcessOutput output;
        try
        {
            output = await ProcessRunner.RunAsync(
                fileName,
                arguments,
                TimeSpan.FromMinutes(10),
                cancellationToken,
                line =>
                {
                    if (!TryParseFindLine(line, out var file))
                    {
                        return;
                    }

                    files.Add(file);
                    parsed++;

                    if (parsed % 50 == 0)
                    {
                        progress.Report($"[INFO] {parsed} large files found so far...");
                    }
                });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            progress.Report($"[ERROR] Large-file search failed: {ex.Message}");
            return;
        }

        if (output.Cancelled)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (output.TimedOut)
        {
            progress.Report("[WARN] Large-file search timed out; showing partial results.");
        }
        else if (output.ExitCode != 0 && parsed == 0)
        {
            progress.Report(
                $"[WARN] Large-file search returned {output.ExitCode}: " +
                FirstLine(output.Stderr));
        }
    }

    private static List<string> RootArguments(string command) =>
        ["-n", "--", "/bin/bash", "-c", command];

    /// <summary>
    /// Builds the list of starting points for a privileged scan. Btrfs
    /// subvolumes such as /home or /var/cache have their own device number, so
    /// `find -xdev /` would skip them; each mount is scanned as its own root.
    /// </summary>
    private static async Task<List<string>> RootRootsAsync(CancellationToken cancellationToken)
    {
        var roots = new List<string> { "/" };

        try
        {
            var mounts = await ProcessRunner.RunAsync(
                "findmnt",
                ["-t", "btrfs", "-n", "-l", "-o", "TARGET"],
                TimeSpan.FromSeconds(15),
                cancellationToken);

            if (mounts.ExitCode == 0)
            {
                foreach (var line in mounts.Stdout.Split(
                             '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (line.StartsWith("/", StringComparison.Ordinal) &&
                        !roots.Contains(line, StringComparer.Ordinal))
                    {
                        roots.Add(line);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Mount discovery is best-effort; "/" is always scanned.
        }

        return roots;
    }

    private static string BuildFindCommand(IReadOnlyList<string> roots, long minimumBytes)
    {
        string paths = string.Join(" ", roots.Select(ShellHelper.Quote));
        string prune =
            "\\( -path '/proc' -o -path '/sys' -o -path '/dev' -o -path '/run' " +
            "-o -path '*/.snapshots' \\) -prune -o";

        // GNU find: -size +Nc means strictly greater than N bytes, so use N-1
        // to include files of exactly the minimum size.
        long threshold = Math.Max(0, minimumBytes - 1);

        // stderr is silenced so permission errors do not pollute the console.
        return $"find {paths} -xdev {prune} -type f -size +{threshold}c " +
               "-printf '%s\\t%T@\\t%p\\n' 2>/dev/null";
    }

    private static List<string> UserRoots()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] candidates =
        [
            home,
            "/var/cache",
            "/var/log",
            "/var/tmp",
            "/tmp",
            "/opt",
            "/srv",
            "/usr/local"
        ];

        return candidates
            .Where(Directory.Exists)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    internal static bool TryParseFindLine(string line, out LargeFile file)
    {
        file = null!;
        var parts = line.Split('\t', 3);
        if (parts.Length != 3)
        {
            return false;
        }

        if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var epoch))
        {
            return false;
        }

        string path = parts[2];
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        DateTime modified;
        try
        {
            modified = DateTimeOffset.FromUnixTimeSeconds((long)epoch).LocalDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            modified = DateTime.MinValue;
        }

        file = new LargeFile
        {
            FullPath = path,
            SizeBytes = size,
            ModifiedAt = modified,
            Kind = Classify(path)
        };

        return true;
    }

    internal static string Classify(string path)
    {
        string lower = path.ToLowerInvariant();

        if (lower.Contains("/.snapshots/", StringComparison.Ordinal))
        {
            return "Snapshot";
        }

        if (lower.Contains("/.local/share/libvirt/", StringComparison.Ordinal) ||
            lower.Contains("/libvirt/images/", StringComparison.Ordinal) ||
            lower.EndsWith(".qcow2", StringComparison.Ordinal) ||
            lower.EndsWith(".vdi", StringComparison.Ordinal) ||
            lower.EndsWith(".vmdk", StringComparison.Ordinal))
        {
            return "VM image";
        }

        if (lower.Contains("/.android/avd/", StringComparison.Ordinal))
        {
            return "Android AVD";
        }

        if (lower.Contains("/.ollama/models/", StringComparison.Ordinal))
        {
            return "Model cache";
        }

        if (lower.Contains("/var/cache/pacman/", StringComparison.Ordinal) ||
            lower.Contains("/var/cache/apt/", StringComparison.Ordinal) ||
            lower.Contains("/var/cache/dnf/", StringComparison.Ordinal) ||
            lower.Contains("/var/cache/zypp/", StringComparison.Ordinal))
        {
            return "Package cache";
        }

        if (lower.Contains("/.git/objects/pack/", StringComparison.Ordinal))
        {
            return "Git pack";
        }

        if (lower.EndsWith(".iso", StringComparison.Ordinal) ||
            lower.EndsWith(".img", StringComparison.Ordinal))
        {
            return "Disk image";
        }

        if (lower.Contains("/.cache/", StringComparison.Ordinal))
        {
            return "Cache file";
        }

        return "File";
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "";
}
