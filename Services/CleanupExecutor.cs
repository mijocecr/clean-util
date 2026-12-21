using System;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;

namespace CLEAN_Util.Services;

/// <summary>Per-item result of a real cleanup.</summary>
public sealed record CleanupItemResult(
    bool Success,
    long FreedBytes,
    long RemainingBytes,
    string Message,
    bool Skipped = false);

/// <summary>
/// Executes the exact actions captured by the scan. It measures the target
/// before and after each action so the UI can report real freed bytes and keep
/// any residual size visible.
/// </summary>
public static class CleanupExecutor
{
    public static Task<CleanupItemResult> ExecuteAsync(
        ScanItem item,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(item, progress, cancellationToken, PackageManagerLock.DefaultProbe);
    }

    internal static async Task<CleanupItemResult> ExecuteAsync(
        ScanItem item,
        IProgress<string> progress,
        CancellationToken cancellationToken,
        IPackageManagerLockProbe lockProbe)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Package-manager databases and caches must not be touched while the
        // manager itself is running. Re-check at execution time because the
        // state may have changed since the scan.
        if (item.PackageManager is { Length: > 0 } manager)
        {
            var lockStatus = await PackageManagerLock
                .CheckAsync(manager, lockProbe, cancellationToken)
                .ConfigureAwait(false);

            if (lockStatus.IsBusy)
            {
                string reason = lockStatus.Reason ?? "The package manager is busy.";
                item.Status = "Package manager busy";
                progress.Report($"[SKIP] {item.Category}: {reason}");
                return new CleanupItemResult(
                    Success: false,
                    FreedBytes: 0,
                    RemainingBytes: item.EstimatedBytes,
                    Message: reason,
                    Skipped: true);
            }

            if (lockStatus.IsUnknown)
            {
                progress.Report(
                    $"[WARN] {item.Category}: {lockStatus.Reason ?? "the package manager lock could not be verified."}");
            }

            // The scan may have marked the item busy; the manager is free now
            // (or proceeding with a verified warning), so remove the stale tag.
            item.Status = null;
        }

        long before = await MeasureAsync(item, progress, cancellationToken)
            .ConfigureAwait(false);
        progress.Report($"[EXEC] {item.Category} → {item.TargetPathOrCommand}");
        progress.Report($"[EXEC] {item.Action.Description}");

        CleanupActionResult actionResult;
        try
        {
            actionResult = await item.Action.ExecuteAsync(progress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            progress.Report($"[ERROR] {item.Category}: {ex.Message}");
            return new CleanupItemResult(false, 0, before, ex.Message);
        }

        long after = await MeasureAsync(item, progress, cancellationToken)
            .ConfigureAwait(false);
        long freed = Math.Max(0, before - after);

        if (actionResult.Success)
        {
            item.Status = null;
            progress.Report(
                $"[OK] {item.Category}: freed {ByteFormatter.Format(freed)} " +
                $"(remaining {ByteFormatter.Format(after)}).");
        }
        else
        {
            progress.Report($"[ERR] {item.Category}: {actionResult.Message}");
        }

        return new CleanupItemResult(
            actionResult.Success, freed, after, actionResult.Message);
    }

    private static async Task<long> MeasureAsync(
        ScanItem item,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (item.Action.MeasurementPaths.Count == 0)
        {
            return 0;
        }

        try
        {
            return await SizeProbe.GetSizeAsync(
                    item.Action.MeasurementPaths, item.RequiresRoot, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            progress.Report($"[WARN] Could not measure {item.Category}: {ex.Message}");
            return 0;
        }
    }
}
