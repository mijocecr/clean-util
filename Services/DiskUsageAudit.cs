using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;

namespace CLEAN_Util.Services;

/// <summary>One directory on the system disk and its apparent size in bytes.</summary>
public sealed record DiskUsageEntry(string Path, long Bytes);

/// <summary>
/// Read-only breakdown of the space used on the system disk. Unlike the
/// cleanup scan, it measures every large directory so the user can see what is
/// filling the disk even when no cleanup candidate is available.
/// </summary>
public sealed record DiskUsageAuditResult(
    IReadOnlyList<DiskUsageEntry> Directories,
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> Warnings);

/// <summary>Machine-readable report for `CLEAN-Util usage --json`.</summary>
public sealed record DiskUsageReport(
    int SchemaVersion,
    string GeneratedAtUtc,
    long DiskTotalBytes,
    long DiskFreeBytes,
    IReadOnlyList<string> Roots,
    IReadOnlyList<DiskUsageEntry> Directories,
    IReadOnlyList<DiskUsageEntry> LargestFiles,
    IReadOnlyList<string> Warnings);

public static class DiskUsageAudit
{
    public const int DefaultTop = 25;
    public const long DefaultMinBytes = 100L * 1024 * 1024;
    private const int Depth = 4;
    private const int TimeoutMs = 180_000;

    /// <summary>
    /// Measures the largest directories on the root filesystem and on every
    /// Btrfs subvolume that belongs to the same device (for example /home,
    /// /var/cache or /.snapshots). Each mount is scanned with <c>du -x</c>, so
    /// subvolumes are never counted twice and external disks are excluded.
    /// </summary>
    public static async Task<DiskUsageAuditResult> ScanAsync(
        bool canUseRoot,
        int top = DefaultTop,
        long minBytes = DefaultMinBytes,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        int effectiveTop = top > 0 ? top : DefaultTop;
        long effectiveMin = Math.Max(0, minBytes);
        var roots = await GetRootsAsync(cancellationToken);
        var entries = new List<DiskUsageEntry>();
        var warnings = new List<string>();

        progress?.Report(
            $"[INFO] Measuring disk usage on {roots.Count} local mount(s) " +
            $"(depth {Depth}, minimum {ByteFormatter.Format(effectiveMin)})...");

        foreach (string root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string command = $"du -B1 -d {Depth} -x -- {ShellHelper.Quote(root)}";
            var result = await Task.Run(
                () => canUseRoot
                    ? ShellHelper.EjecutarComoRoot(command, TimeoutMs)
                    : ShellHelper.Ejecutar(command, TimeoutMs),
                cancellationToken);

            var found = 0;
            foreach (string line in result.Stdout.Split(
                         '\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParseDuLine(line.TrimEnd('\r'), out var entry))
                {
                    entries.Add(entry);
                    found++;
                }
            }

            if (found == 0)
            {
                warnings.Add($"Could not measure disk usage under {root}.");
            }
            else if (result.ExitCode != 0)
            {
                warnings.Add(
                    $"Some directories under {root} are not readable by the current user.");
            }
        }

        if (!canUseRoot && warnings.Count > 0)
        {
            warnings.Add("Enable admin access for a complete measurement of system directories.");
        }

        var selected = SelectTopEntries(entries, roots, effectiveTop, effectiveMin);
        foreach (var entry in selected)
        {
            progress?.Report($"[INFO] {ByteFormatter.Format(entry.Bytes)}  {entry.Path}");
        }

        progress?.Report($"[INFO] Disk usage: {selected.Count} directory(ies) listed.");

        return new DiskUsageAuditResult(selected, roots, warnings);
    }

    /// <summary>
    /// Returns "/" plus every mounted Btrfs subvolume that belongs to the same
    /// device as the root filesystem. Other disks and mount types are ignored.
    /// </summary>
    internal static async Task<List<string>> GetRootsAsync(CancellationToken cancellationToken)
    {
        var roots = new List<string> { "/" };
        string rootDevice = RootDeviceName();

        var result = await Task.Run(
            () => ShellHelper.Ejecutar(
                "findmnt -t btrfs -n -l -o TARGET,SOURCE", 15_000),
            cancellationToken);

        if (result.ExitCode == 0)
        {
            foreach (string line in result.Stdout.Split(
                         '\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Trim().Split(
                    (char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2)
                {
                    continue;
                }

                string target = parts[0];
                string source = parts[1];
                if (!Path.IsPathRooted(target) ||
                    !SameDevice(source, rootDevice))
                {
                    continue;
                }

                string normalized = Path.GetFullPath(target).TrimEnd('/');
                if (normalized.Length == 0)
                {
                    normalized = "/";
                }

                if (!roots.Contains(normalized, StringComparer.Ordinal))
                {
                    roots.Add(normalized);
                }
            }
        }

        return roots
            .OrderBy(path => path.Length)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    internal static string RootDeviceName()
    {
        string source = MountInfoProbe.Read().Source;
        if (string.IsNullOrWhiteSpace(source))
        {
            return string.Empty;
        }

        int bracket = source.IndexOf('[');
        return (bracket > 0 ? source[..bracket] : source).Trim();
    }

    internal static bool SameDevice(string source, string rootDevice)
    {
        if (string.IsNullOrWhiteSpace(rootDevice))
        {
            return true;
        }

        int bracket = source.IndexOf('[');
        string device = (bracket > 0 ? source[..bracket] : source).Trim();
        return string.Equals(device, rootDevice, StringComparison.Ordinal);
    }

    /// <summary>Parses one line of <c>du -B1</c> ("1234\t/path").</summary>
    internal static bool TryParseDuLine(string line, out DiskUsageEntry entry)
    {
        entry = null!;
        int tab = line.IndexOf('\t');
        if (tab <= 0)
        {
            return false;
        }

        string sizeText = line[..tab].Trim();
        string path = line[(tab + 1)..];
        if (!long.TryParse(
                sizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes) ||
            bytes < 0 || !Path.IsPathRooted(path))
        {
            return false;
        }

        entry = new DiskUsageEntry(path, bytes);
        return true;
    }

    /// <summary>
    /// Drops the mount roots themselves (their sizes are reported separately),
    /// deduplicates paths, applies the size floor and keeps the largest entries.
    /// A descendant that holds practically the same bytes as an already kept
    /// ancestor (for example ~/.local and ~/.local/share) is skipped so the
    /// list does not repeat the same space over and over.
    /// </summary>
    internal static List<DiskUsageEntry> SelectTopEntries(
        IEnumerable<DiskUsageEntry> entries,
        IReadOnlyCollection<string> roots,
        int top,
        long minBytes)
    {
        var rootSet = new HashSet<string>(roots, StringComparer.Ordinal);
        int effectiveTop = top > 0 ? top : DefaultTop;

        var candidates = entries
            .Where(entry => !rootSet.Contains(entry.Path) && entry.Bytes >= minBytes)
            .GroupBy(entry => entry.Path, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(entry => entry.Bytes)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .ToList();

        var kept = new List<DiskUsageEntry>();
        foreach (var candidate in candidates)
        {
            if (IsRedundantDescendant(candidate, kept))
            {
                continue;
            }

            kept.Add(candidate);
            if (kept.Count >= effectiveTop)
            {
                break;
            }
        }

        return kept;
    }

    private static bool IsRedundantDescendant(
        DiskUsageEntry candidate,
        IReadOnlyList<DiskUsageEntry> kept)
    {
        foreach (var parent in kept)
        {
            if (candidate.Path.Length <= parent.Path.Length + 1 ||
                !candidate.Path.StartsWith(parent.Path + "/", StringComparison.Ordinal))
            {
                continue;
            }

            // Candidate is a child of an already listed directory. Repeat it
            // only when it explains a meaningful part of that directory.
            if (parent.Bytes > 0 && candidate.Bytes >= parent.Bytes * 0.9)
            {
                return true;
            }
        }

        return false;
    }
}
