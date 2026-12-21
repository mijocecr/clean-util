using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;

namespace CLEAN_Util.Services;

/// <summary>
/// Deletes everything inside one or more directories but keeps the directories
/// themselves. It is used for caches and the trash, never for system roots.
/// </summary>
public sealed class DeleteContentsAction : CleanupAction
{
    private readonly IReadOnlyList<string> _directories;
    private readonly bool _asRoot;
    private readonly string _description;

    public DeleteContentsAction(
        IReadOnlyList<string> directories,
        bool asRoot,
        string description)
    {
        _directories = directories;
        _asRoot = asRoot;
        _description = description;
    }

    public override string Description => _description;

    public override IReadOnlyList<string> MeasurementPaths => _directories;

    public override async Task<CleanupActionResult> ExecuteAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        foreach (var directory in _directories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsSafeDirectory(directory))
            {
                return CleanupActionResult.Failed($"Refusing to delete an unsafe path: {directory}");
            }

            if (!Directory.Exists(directory))
            {
                progress.Report($"[INFO] Already empty: {directory}");
                continue;
            }

            progress.Report($"[DELETE] Clearing {directory}");

            if (_asRoot)
            {
                var result = await DeleteAsRootAsync(directory, cancellationToken);
                if (!result.Success)
                {
                    return result;
                }
            }
            else
            {
                // Managed deletion walks the whole directory tree and can take
                // seconds. Never do it on a caller's UI thread.
                var result = await Task.Run(
                    () => DeleteAsUser(directory, progress, cancellationToken),
                    cancellationToken);
                if (!result.Success)
                {
                    return result;
                }
            }
        }

        return CleanupActionResult.Ok("Targets cleared.");
    }

    private static async Task<CleanupActionResult> DeleteAsRootAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        // Quote the directory and use find so hidden entries are included too.
        var command =
            $"find {ShellHelper.Quote(directory)} -mindepth 1 -maxdepth 1 -exec rm -rf -- {{}} +";

        var result = await Task.Run(
            () => ShellHelper.EjecutarComoRoot(command, ShellHelper.LongTimeoutMs),
            cancellationToken);

        if (result.ExitCode == 0 || !Directory.Exists(directory))
        {
            return CleanupActionResult.Ok("Cleared.");
        }

        return CleanupActionResult.Failed(
            string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr);
    }

    private static CleanupActionResult DeleteAsUser(
        string directory,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        int deleted = 0;
        int failed = 0;

        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var attributes = File.GetAttributes(entry);
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                bool isLink = (attributes & FileAttributes.ReparsePoint) != 0;

                if (isDirectory && !isLink)
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.Delete(entry);
                }

                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                progress.Report($"[WARN] Could not remove {entry}: {ex.Message}");
            }
        }

        return failed == 0
            ? CleanupActionResult.Ok($"Removed {deleted} entries.")
            : CleanupActionResult.Failed($"Removed {deleted} entries; {failed} could not be removed.");
    }

    internal static bool IsSafeDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path).TrimEnd('/');
        }
        catch (Exception)
        {
            return false;
        }

        if (full.Length == 0)
        {
            return false;
        }

        string home = Path.GetFullPath(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('/');

        string[] forbidden =
        [
            "/", "/home", "/root", "/usr", "/var", "/etc", "/boot",
            "/dev", "/proc", "/sys", "/run", "/tmp", "/opt", "/srv", home
        ];

        return !forbidden.Contains(full, StringComparer.Ordinal);
    }
}

/// <summary>
/// Runs a package-manager, journal or coredump command captured during the
/// scan. All commands are fixed strings built by the scanner; dynamic values
/// are quoted there.
/// </summary>
public sealed class CommandAction : CleanupAction
{
    private readonly string _command;
    private readonly bool _asRoot;
    private readonly IReadOnlyList<string> _measurementPaths;
    private readonly IReadOnlyList<string>? _previewPaths;
    private readonly string _description;

    public CommandAction(
        string command,
        bool asRoot,
        IReadOnlyList<string> measurementPaths,
        string description,
        IReadOnlyList<string>? previewPaths = null)
    {
        _command = command;
        _asRoot = asRoot;
        _measurementPaths = measurementPaths;
        _previewPaths = previewPaths;
        _description = description;
    }

    public override string Description => _description;

    public override IReadOnlyList<string> MeasurementPaths => _measurementPaths;

    public override IReadOnlyList<string> PreviewPaths => _previewPaths ?? _measurementPaths;

    public override IReadOnlyList<string> Commands => [_command];

    public override async Task<CleanupActionResult> ExecuteAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report($"[EXEC] {ShellHelper.RedactSecrets(_command)}");

        var result = await Task.Run(
            () => _asRoot
                ? ShellHelper.EjecutarComoRoot(_command, 300_000)
                : ShellHelper.Ejecutar(_command, 300_000),
            cancellationToken);

        foreach (var line in SplitLines(result.Stdout))
        {
            progress.Report($"[OUT] {line}");
        }

        foreach (var line in SplitLines(result.Stderr))
        {
            progress.Report($"[ERR] {line}");
        }

        if (result.ExitCode == 0)
        {
            return CleanupActionResult.Ok("Command completed.");
        }

        var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        return CleanupActionResult.Failed(
            $"Command exited with code {result.ExitCode}: {detail.Trim()}");
    }

    private static IEnumerable<string> SplitLines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0);
}
