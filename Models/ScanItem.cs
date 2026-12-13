namespace CLEAN_Util.Models;

/// <summary>
/// A single cleanup candidate discovered by a module during a scan.
/// Scanning is read-only: an item only describes what *could* be removed.
/// </summary>
public sealed class ScanItem
{
    /// <summary>Stable identifier of the item.</summary>
    public required string Id { get; init; }

    /// <summary>Module or subsystem that produced the item (for example "apt", "journal", "btrfs").</summary>
    public required string Category { get; init; }

    /// <summary>Path or command the item refers to, as shown in the UI.</summary>
    public required string TargetPathOrCommand { get; init; }

    /// <summary>
    /// Estimated reclaimable size in bytes. It is refreshed after a cleanup
    /// with the remaining size of the target.
    /// </summary>
    public long EstimatedBytes { get; set; }

    /// <summary>Risk level assigned by the module.</summary>
    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    /// <summary>Extra information shown in the details column.</summary>
    public required string Details { get; init; }

    /// <summary>Whether cleaning this item requires administrative privileges.</summary>
    public bool RequiresRoot { get; init; }

    /// <summary>
    /// Package manager whose lock must be free before this item can be cleaned.
    /// Null for items that do not touch a package manager database or cache.
    /// </summary>
    public string? PackageManager { get; init; }

    /// <summary>
    /// Transient state shown next to the item (for example
    /// "Package manager busy"). It is refreshed by the executor.
    /// </summary>
    public string? Status { get; set; }

    /// <summary>Whether the user selected the item for cleaning.</summary>
    public bool IsSelected { get; set; }

    /// <summary>Exact operation captured by the scan for this item.</summary>
    public required CleanupAction Action { get; init; }
}
