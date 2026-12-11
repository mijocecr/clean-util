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
    string Message);

/// <summary>
/// Executes the exact actions captured by the scan. It measures the target
/// before and after each action so the UI can report real freed bytes and keep
/// any residual size visible.
/// </summary>
public static class CleanupExecutor
{
    public static async Task<CleanupItemResult> ExecuteAsync(
        ScanItem item,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        long before = await MeasureAsync(item, progress, cancellationToken);
        progress.Report($"[EXEC] {item.Category} → {item.TargetPathOrCommand}");
        progress.Report($"[EXEC] {item.Action.Description}");

        CleanupActionResult actionResult;
        try
        {
            actionResult = await item.Action.ExecuteAsync(progress, cancellationToken);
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

        long after = await MeasureAsync(item, progress, cancellationToken);
        long freed = Math.Max(0, before - after);

        if (actionResult.Success)
        {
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
                item.Action.MeasurementPaths, item.RequiresRoot, cancellationToken);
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
