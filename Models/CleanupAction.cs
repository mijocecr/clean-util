using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CLEAN_Util.Models;

/// <summary>
/// Result of executing one cleanup action.
/// </summary>
public sealed record CleanupActionResult(bool Success, string Message)
{
    public static CleanupActionResult Ok(string message) => new(true, message);

    public static CleanupActionResult Failed(string message) => new(false, message);
}

/// <summary>
/// Operation that can be executed to clean a <see cref="ScanItem"/>.
///
/// Actions are created during the scan, when the exact paths and commands were
/// discovered. The executor never guesses a target again: it runs the action
/// that produced the row the user reviewed and confirmed.
/// </summary>
public abstract class CleanupAction
{
    /// <summary>Human-readable description of the action, shown in the log.</summary>
    public abstract string Description { get; }

    /// <summary>
    /// Paths that are measured before and after the action to calculate the
    /// space that was really freed. Empty when the action cannot be measured.
    /// </summary>
    public virtual IReadOnlyList<string> MeasurementPaths => Array.Empty<string>();

    /// <summary>
    /// Paths shown in the confirmation preview. They may differ from
    /// <see cref="MeasurementPaths"/> when the real measurement needs a broader
    /// directory than the object the user is selecting.
    /// </summary>
    public virtual IReadOnlyList<string> PreviewPaths => MeasurementPaths;

    /// <summary>Exact commands the action runs, shown before confirmation.</summary>
    public virtual IReadOnlyList<string> Commands => Array.Empty<string>();

    /// <summary>Executes the action. Implementations must be cancellation-aware.</summary>
    public abstract Task<CleanupActionResult> ExecuteAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken);
}
