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

/// <summary>Result of deleting one snapshot.</summary>
public sealed record SnapshotDeleteResult(bool Success, string Message);

/// <summary>Result of enabling or disabling Btrfs quotas.</summary>
public sealed record QuotaChangeResult(bool Success, string Message);

/// <summary>
/// Lists and deletes real Btrfs snapshots. Snapper snapshots are managed with
/// `snapper delete`; native snapshots under .snapshots use
/// `btrfs subvolume delete`. Both require sudo.
/// </summary>
public static class SnapshotService
{
    public static async Task<List<BtrfsSnapshot>> ListAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (CommandLocator.Exists("snapper"))
        {
            var (snapperSnapshots, managesSnapshots) =
                await ListSnapperAsync(progress, cancellationToken);

            // When Snapper manages snapshots, delete through Snapper even if
            // the list is empty: touching its .snapshots directories directly
            // would desynchronise the Snapper database.
            if (managesSnapshots)
            {
                return snapperSnapshots;
            }
        }

        progress.Report("[INFO] No Snapper snapshots found; looking for native Btrfs snapshots...");
        return await ListNativeAsync(progress, cancellationToken);
    }

    /// <summary>
    /// Lists the mount points of every mounted Btrfs filesystem. Quota
    /// commands are only ever built from this trusted list, never from raw
    /// paths supplied by the caller.
    /// </summary>
    public static async Task<List<string>> GetBtrfsMountsAsync(
        CancellationToken cancellationToken)
    {
        var result = await Task.Run(
            () => ShellHelper.Ejecutar("findmnt -t btrfs -n -l -o TARGET", 15_000),
            cancellationToken);

        if (result.ExitCode != 0)
        {
            return [];
        }

        return result.Stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathRooted)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Maps snapshot subvolume paths to the Btrfs mount points that contain
    /// them. The longest matching mount wins, so a snapshot on /home is not
    /// attributed to / when both are separate Btrfs mounts.
    /// </summary>
    internal static IReadOnlyList<string> ResolveQuotaMounts(
        IEnumerable<string> paths,
        IEnumerable<string> btrfsMounts)
    {
        var mounts = btrfsMounts
            .Where(mount => !string.IsNullOrWhiteSpace(mount) && Path.IsPathRooted(mount))
            .Select(NormalizeMountPath)
            .Where(mount => mount.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var resolved = new List<string>();
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            string? best = null;
            foreach (string mount in mounts)
            {
                string prefix = mount == "/" ? "/" : mount + "/";
                if (full == mount || full.StartsWith(prefix, StringComparison.Ordinal))
                {
                    if (best is null || mount.Length > best.Length)
                    {
                        best = mount;
                    }
                }
            }

            if (best is not null && !resolved.Contains(best))
            {
                resolved.Add(best);
            }
        }

        return resolved;
    }

    /// <summary>
    /// Returns true when quotas are enabled on every supplied mount, false
    /// when they are disabled on at least one, and null when the state cannot
    /// be read.
    /// </summary>
    public static async Task<bool?> AreQuotasEnabledAsync(
        IReadOnlyList<string> mountPoints,
        CancellationToken cancellationToken)
    {
        if (mountPoints.Count == 0)
        {
            return null;
        }

        bool enabled = true;
        foreach (string mount in mountPoints)
        {
            bool? state = await GetQuotaEnabledAsync(mount, cancellationToken);
            if (state is null)
            {
                return null;
            }

            enabled &= state.Value;
        }

        return enabled;
    }

    /// <summary>
    /// Enables or disables Btrfs quotas on the filesystem(s) that hold the
    /// supplied mount points. Enabling waits for the initial rescan so the
    /// snapshot list can show real sizes immediately.
    /// </summary>
    public static async Task<QuotaChangeResult> SetQuotasEnabledAsync(
        IReadOnlyList<string> mountPoints,
        bool enable,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var btrfsMounts = await GetBtrfsMountsAsync(cancellationToken);
        var targets = ResolveQuotaMounts(mountPoints, btrfsMounts);
        if (targets.Count == 0)
        {
            return new QuotaChangeResult(
                false, "No Btrfs mount point matched the selected snapshots.");
        }

        bool changed = false;
        foreach (string target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool? current = await GetQuotaEnabledAsync(target, cancellationToken);
            if (current is null)
            {
                return new QuotaChangeResult(
                    false, $"Could not read the Btrfs quota state of {target}.");
            }

            // Two paths can belong to the same filesystem, so skip mounts that
            // an earlier iteration already changed.
            if (current.Value == enable)
            {
                progress.Report(
                    $"[INFO] Quotas already {(enable ? "enabled" : "disabled")} on {target}.");
                continue;
            }

            string command =
                $"btrfs quota {(enable ? "enable" : "disable")} {ShellHelper.Quote(target)}";
            progress.Report($"[QUOTA] {command}");
            var result = await RunRootAsync(command, 120_000, cancellationToken);
            LogOutput(result.Stdout, result.Stderr, progress);

            if (result.ExitCode != 0)
            {
                return new QuotaChangeResult(false, FirstError(result.Stderr, result.Stdout));
            }

            changed = true;

            if (enable)
            {
                // `quota enable` starts an initial rescan, but Snapper and
                // `btrfs filesystem du` only report reliable sizes once it has
                // finished. Waiting keeps the next snapshot list accurate.
                string rescan = $"btrfs quota rescan -w {ShellHelper.Quote(target)}";
                progress.Report($"[QUOTA] {rescan}");
                var rescanResult = await RunRootAsync(rescan, 900_000, cancellationToken);
                LogOutput(rescanResult.Stdout, rescanResult.Stderr, progress);

                if (rescanResult.ExitCode != 0)
                {
                    progress.Report(
                        "[WARN] Quotas are enabled, but the initial rescan did not " +
                        "finish. Sizes may stay unavailable until it completes.");
                }
            }
        }

        return changed
            ? new QuotaChangeResult(
                true, enable ? "Btrfs quotas enabled." : "Btrfs quotas disabled.")
            : new QuotaChangeResult(
                true,
                enable ? "Btrfs quotas were already enabled." : "Btrfs quotas were already disabled.");
    }

    public static async Task<SnapshotDeleteResult> DeleteAsync(
        BtrfsSnapshot snapshot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (snapshot.Backend == SnapshotBackend.Snapper)
        {
            if (string.IsNullOrWhiteSpace(snapshot.SnapperConfig) || snapshot.SnapperNumber is null)
            {
                return new SnapshotDeleteResult(false, "Snapper metadata is missing.");
            }

            var command =
                $"snapper --config {ShellHelper.Quote(snapshot.SnapperConfig)} " +
                $"delete --sync {snapshot.SnapperNumber.Value}";

            progress.Report($"[DELETE] {command}");
            var result = await RunRootAsync(command, 300_000, cancellationToken);
            LogOutput(result.Stdout, result.Stderr, progress);

            return result.ExitCode == 0
                ? new SnapshotDeleteResult(true, "Snapshot deleted.")
                : new SnapshotDeleteResult(
                    false,
                    string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr);
        }

        if (!IsSafeSnapshotPath(snapshot.SnapshotPath))
        {
            return new SnapshotDeleteResult(
                false, $"Refusing to delete an unsafe snapshot path: {snapshot.SnapshotPath}");
        }

        var nativeCommand =
            $"btrfs subvolume delete -- {ShellHelper.Quote(snapshot.SnapshotPath)}";

        progress.Report($"[DELETE] {nativeCommand}");
        var nativeResult = await RunRootAsync(nativeCommand, 300_000, cancellationToken);
        LogOutput(nativeResult.Stdout, nativeResult.Stderr, progress);

        return nativeResult.ExitCode == 0
            ? new SnapshotDeleteResult(true, "Snapshot deleted.")
            : new SnapshotDeleteResult(
                false,
                string.IsNullOrWhiteSpace(nativeResult.Stderr)
                    ? nativeResult.Stdout
                    : nativeResult.Stderr);
    }

    private static async Task<(List<BtrfsSnapshot> Snapshots, bool ManagesSnapshots)> ListSnapperAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var snapshots = new List<BtrfsSnapshot>();
        bool configDirectoryPresent = await Task.Run(HasSnapperConfigs, cancellationToken)
            .ConfigureAwait(false);

        var configsCommand =
            "snapper --csvout --separator ';' list-configs --columns config,subvolume";
        var configs = await RunRootAsync(configsCommand, 60_000, cancellationToken);
        if (configs.ExitCode != 0)
        {
            progress.Report($"[WARN] snapper list-configs failed: {FirstError(configs.Stderr, configs.Stdout)}");
            return (snapshots, configDirectoryPresent);
        }

        var configRows = CsvParser.Parse(configs.Stdout, ';');
        if (configRows.Count < 2)
        {
            return (snapshots, configDirectoryPresent);
        }

        var configHeader = configRows[0];
        int configIndex = IndexOf(configHeader, "config");
        int subvolumeIndex = IndexOf(configHeader, "subvolume");

        if (configIndex < 0)
        {
            return (snapshots, configDirectoryPresent);
        }

        bool managesSnapshots = configDirectoryPresent;
        foreach (var row in configRows.Skip(1))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string config = Field(row, configIndex);
            if (string.IsNullOrWhiteSpace(config))
            {
                continue;
            }

            managesSnapshots = true;

            string subvolume = subvolumeIndex >= 0
                ? Field(row, subvolumeIndex)
                : "/";

            progress.Report($"[INFO] Reading Snapper configuration '{config}'...");
            var listed = await ListSnapperConfigAsync(
                config, subvolume, progress, cancellationToken);

            snapshots.AddRange(listed);
        }

        return (snapshots, managesSnapshots);
    }

    /// <summary>
    /// Snapper keeps one configuration file per managed subvolume under
    /// /etc/snapper/configs. Its presence means native deletions must be left
    /// out even if `snapper list` fails transitorily.
    /// </summary>
    private static bool HasSnapperConfigs()
    {
        try
        {
            return Directory.Exists("/etc/snapper/configs") &&
                   Directory.EnumerateFiles("/etc/snapper/configs").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<List<BtrfsSnapshot>> ListSnapperConfigAsync(
        string config,
        string subvolume,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var snapshots = new List<BtrfsSnapshot>();

        const string columns =
            "config,subvolume,number,default,active,type,pre-number,date,user," +
            "used-space,cleanup,description,userdata,read-only";

        string command =
            $"snapper --csvout --separator ';' --config {ShellHelper.Quote(config)} " +
            $"list --columns {ShellHelper.Quote(columns)}";

        var result = await RunRootAsync(command, 120_000, cancellationToken);

        // Older Snapper versions do not expose the read-only column. Retry
        // with the columns that have been available for years.
        if (result.ExitCode != 0)
        {
            const string legacyColumns =
                "config,subvolume,number,default,active,type,pre-number,date,user," +
                "used-space,cleanup,description,userdata";

            command =
                $"snapper --csvout --separator ';' --config {ShellHelper.Quote(config)} " +
                $"list --columns {ShellHelper.Quote(legacyColumns)}";

            result = await RunRootAsync(command, 120_000, cancellationToken);
        }

        if (result.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] snapper list failed for '{config}': {FirstError(result.Stderr, result.Stdout)}");
            return snapshots;
        }

        var rows = CsvParser.Parse(result.Stdout, ';');
        if (rows.Count < 2)
        {
            return snapshots;
        }

        var header = rows[0];
        bool? quotasEnabled = null;
        bool warnedQuotas = false;

        foreach (var row in rows.Skip(1))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string numberText = Field(row, IndexOf(header, "number"));
            int number = ParseSnapshotNumber(numberText);
            if (number <= 0)
            {
                continue;
            }

            string active = Field(row, IndexOf(header, "active"));
            string isDefault = Field(row, IndexOf(header, "default"));

            if (IsActiveOrDefaultSnapshot(active, isDefault))
            {
                progress.Report(
                    $"[INFO] Skipping active/default Snapper snapshot #{number}.");
                continue;
            }

            string dateText = Field(row, IndexOf(header, "date"));
            if (!TryParseDate(dateText, out var createdAt))
            {
                continue;
            }

            string rowSubvolume = Field(row, IndexOf(header, "subvolume"));
            if (string.IsNullOrWhiteSpace(rowSubvolume))
            {
                rowSubvolume = subvolume;
            }

            string snapshotPath = Path.Combine(
                rowSubvolume, ".snapshots", number.ToString(CultureInfo.InvariantCulture), "snapshot");

            string usedSpaceText = Field(row, IndexOf(header, "used-space"));
            long exclusiveBytes = ParseSize(usedSpaceText);
            bool sizeKnown = true;

            // Snapper leaves used-space empty when Btrfs quotas (qgroups) are
            // disabled. The per-snapshot fallback then walks the whole tree,
            // takes several seconds and still cannot report a trustworthy
            // exclusive size, so it is only attempted with quotas enabled.
            if (string.IsNullOrWhiteSpace(usedSpaceText))
            {
                quotasEnabled ??= await HasQuotasEnabledAsync(rowSubvolume, cancellationToken);

                if (quotasEnabled == true)
                {
                    var measured = await GetExclusiveBytesAsync(snapshotPath, cancellationToken);
                    if (measured is { } bytes)
                    {
                        exclusiveBytes = bytes;
                    }
                    else
                    {
                        sizeKnown = false;
                    }
                }
                else
                {
                    sizeKnown = false;

                    if (!warnedQuotas)
                    {
                        progress.Report(
                            "[WARN] Btrfs quotas are disabled; snapshot sizes cannot be " +
                            "calculated. The list is shown without sizes.");
                        warnedQuotas = true;
                    }
                }
            }

            string readOnlyText = Field(row, IndexOf(header, "read-only"));
            bool isReadOnly = !string.Equals(readOnlyText, "no", StringComparison.OrdinalIgnoreCase);

            string type = Field(row, IndexOf(header, "type"));
            string cleanup = Field(row, IndexOf(header, "cleanup"));
            string description = Field(row, IndexOf(header, "description"));

            var details = new List<string> { "snapper", $"#{number}" };
            if (!string.IsNullOrWhiteSpace(type))
            {
                details.Add(type);
            }

            if (!string.IsNullOrWhiteSpace(cleanup))
            {
                details.Add(cleanup);
            }

            if (!string.IsNullOrWhiteSpace(description))
            {
                details.Add(description);
            }

            if (!sizeKnown)
            {
                details.Add("size unavailable");
            }

            snapshots.Add(new BtrfsSnapshot
            {
                SnapshotPath = snapshotPath,
                SubvolumePath = rowSubvolume,
                CreatedAt = createdAt,
                ExclusiveBytes = exclusiveBytes,
                SizeKnown = sizeKnown,
                IsReadOnly = isReadOnly,
                Details = string.Join(" · ", details),
                Backend = SnapshotBackend.Snapper,
                SnapperConfig = config,
                SnapperNumber = number
            });
        }

        progress.Report($"[INFO] {config}: {snapshots.Count} snapshots.");
        return snapshots;
    }

    private static async Task<List<BtrfsSnapshot>> ListNativeAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var snapshots = new List<BtrfsSnapshot>();
        var mounts = await Task.Run(
                () => ShellHelper.Ejecutar("findmnt -t btrfs -n -l -o TARGET", 15_000),
                cancellationToken)
            .ConfigureAwait(false);

        if (mounts.ExitCode != 0)
        {
            progress.Report($"[WARN] Could not list Btrfs mounts: {FirstError(mounts.Stderr, mounts.Stdout)}");
            return snapshots;
        }

        bool warnedQuotas = false;

        foreach (var target in mounts.Stdout
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string snapshotsDirectory = Path.Combine(target, ".snapshots");
            string findCommand =
                $"find {ShellHelper.Quote(snapshotsDirectory)} -mindepth 2 -maxdepth 2 " +
                "-type d -name snapshot -print 2>/dev/null";

            var found = await RunRootAsync(findCommand, 120_000, cancellationToken);
            bool quotasEnabled = false;
            bool quotasChecked = false;

            foreach (var path in found.Stdout
                         .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var show = await RunRootAsync(
                    $"btrfs subvolume show -- {ShellHelper.Quote(path)}", 60_000, cancellationToken);

                if (show.ExitCode != 0)
                {
                    continue;
                }

                if (!TryParseSubvolumeShow(show.Stdout, out var createdAt, out bool readOnly))
                {
                    continue;
                }

                long exclusiveBytes = 0;
                bool sizeKnown = true;

                // `btrfs filesystem du` walks the complete snapshot tree. It
                // only yields a trustworthy exclusive size with qgroups, so
                // skip it when quotas are disabled instead of blocking the
                // snapshot list for several minutes.
                if (!quotasChecked)
                {
                    quotasEnabled = await HasQuotasEnabledAsync(target, cancellationToken);
                    quotasChecked = true;
                }

                if (quotasEnabled)
                {
                    var measured = await GetExclusiveBytesAsync(path, cancellationToken);
                    if (measured is { } bytes)
                    {
                        exclusiveBytes = bytes;
                    }
                    else
                    {
                        sizeKnown = false;
                    }
                }
                else
                {
                    sizeKnown = false;

                    if (!warnedQuotas)
                    {
                        progress.Report(
                            "[WARN] Btrfs quotas are disabled; native snapshot sizes " +
                            "cannot be calculated. The list is shown without sizes.");
                        warnedQuotas = true;
                    }
                }

                var details = new List<string> { "btrfs", "native snapshot" };
                if (!sizeKnown)
                {
                    details.Add("size unavailable");
                }

                snapshots.Add(new BtrfsSnapshot
                {
                    SnapshotPath = path,
                    SubvolumePath = target,
                    CreatedAt = createdAt,
                    ExclusiveBytes = exclusiveBytes,
                    SizeKnown = sizeKnown,
                    IsReadOnly = readOnly,
                    Details = string.Join(" · ", details),
                    Backend = SnapshotBackend.Btrfs
                });
            }
        }

        progress.Report($"[INFO] Native Btrfs snapshots: {snapshots.Count}.");
        return snapshots;
    }

    private static async Task<long?> GetExclusiveBytesAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var result = await RunRootAsync(
            $"btrfs filesystem du -s --raw -- {ShellHelper.Quote(path)}",
            120_000,
            cancellationToken);

        if (result.ExitCode != 0)
        {
            return null;
        }

        // Output:
        //   Total Exclusive Set shared Filename
        //   1234  5678     90         /path
        var lines = result.Stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length < 2)
        {
            return null;
        }

        var fields = lines[^1].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 2
               && long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var exclusive)
            ? exclusive
            : null;
    }

    private static async Task<bool> HasQuotasEnabledAsync(
        string subvolume,
        CancellationToken cancellationToken) =>
        await GetQuotaEnabledAsync(subvolume, cancellationToken) == true;

    private static async Task<bool?> GetQuotaEnabledAsync(
        string mountPoint,
        CancellationToken cancellationToken)
    {
        var result = await RunRootAsync(
            $"btrfs quota status {ShellHelper.Quote(mountPoint)}",
            15_000,
            cancellationToken);

        return result.ExitCode == 0 ? IsQuotaEnabled(result.Stdout) : null;
    }

    private static string NormalizeMountPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return full.Length > 1 ? full.TrimEnd('/') : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Active and default Snapper snapshots are the ones a rollback targets;
    /// they must never be offered for deletion.
    /// </summary>
    internal static bool IsActiveOrDefaultSnapshot(string active, string isDefault) =>
        string.Equals(active, "yes", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(isDefault, "yes", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses the output of `btrfs quota status`. Quotas are disabled by
    /// default on most distributions and Snapper cannot report used-space
    /// without them.
    /// </summary>
    internal static bool IsQuotaEnabled(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            int index = line.IndexOf("Enabled:", StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            string value = line[(index + "Enabled:".Length)..].Trim();
            return value.StartsWith("yes", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    internal static bool TryParseSubvolumeShow(
        string output,
        out DateTime createdAt,
        out bool readOnly)
    {
        createdAt = default;
        readOnly = false;

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Creation time:", StringComparison.OrdinalIgnoreCase))
            {
                TryParseDate(trimmed["Creation time:".Length..].Trim(), out createdAt);
            }
            else if (trimmed.StartsWith("Flags:", StringComparison.OrdinalIgnoreCase))
            {
                readOnly = trimmed.Contains("readonly", StringComparison.OrdinalIgnoreCase);
            }
        }

        return createdAt != default;
    }

    internal static bool TryParseDate(string value, out DateTime date)
    {
        string[] formats =
        [
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-dd HH:mm:ss.FFFFFFF",
            "yyyy-MM-ddTHH:mm:ss.FFFFFFF"
        ];

        return DateTime.TryParseExact(
                   value.Trim(), formats, CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeLocal, out date)
               || DateTime.TryParse(
                   value.Trim(), CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeLocal, out date);
    }

    private static bool IsSafeSnapshotPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
        {
            return false;
        }

        string full = Path.GetFullPath(path);
        return full.Contains("/.snapshots/", StringComparison.Ordinal) &&
               full.EndsWith("/snapshot", StringComparison.Ordinal) &&
               !string.Equals(full, "/", StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunRootAsync(
        string command,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => ShellHelper.EjecutarComoRoot(command, timeoutMs),
            cancellationToken);
    }

    private static void LogOutput(
        string stdout,
        string stderr,
        IProgress<string> progress)
    {
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            progress.Report($"[OUT] {line}");
        }

        foreach (var line in stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            progress.Report($"[ERR] {line}");
        }
    }

    private static string FirstError(string stderr, string stdout) =>
        string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();

    private static string Field(IReadOnlyList<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index] : string.Empty;

    private static int IndexOf(IReadOnlyList<string> header, string name)
    {
        for (var i = 0; i < header.Count; i++)
        {
            if (string.Equals(header[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Parses the Snapper snapshot number. In the table output Btrfs adds a
    /// "-", "+" or "*" suffix to mark the mounted/default snapshots; CSV output
    /// can inherit it on some versions.
    /// </summary>
    internal static int ParseSnapshotNumber(string value)
    {
        int index = 0;
        while (index < value.Length && char.IsDigit(value[index]))
        {
            index++;
        }

        return index > 0 &&
               int.TryParse(value[..index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : -1;
    }

    /// <summary>
    /// Parses the values Snapper prints for used space. Depending on the
    /// version and the CSV output it can be a raw byte count ("12345") or a
    /// human-readable size ("1.2 GiB", "512 MiB").
    /// </summary>
    internal static long ParseSize(string value) => HumanSize.Parse(value);
}

/// <summary>Minimal parser for the CSV emitted by Snapper.</summary>
public static class CsvParser
{
    public static List<string[]> Parse(string text, char separator = ',')
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            char current = text[i];

            if (current == '"')
            {
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (current == separator && !inQuotes)
            {
                fields.Add(field.ToString());
                field.Clear();
                continue;
            }

            if ((current == '\n' || current == '\r') && !inQuotes)
            {
                if (current == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                fields.Add(field.ToString());
                field.Clear();

                if (fields.Count > 1 || fields[0].Length > 0)
                {
                    rows.Add(fields.ToArray());
                }

                fields.Clear();
                continue;
            }

            field.Append(current);
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            rows.Add(fields.ToArray());
        }

        return rows;
    }
}
