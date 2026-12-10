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

    /// <summary>Estimated reclaimable size in bytes. Zero when unknown.</summary>
    public long EstimatedBytes { get; init; }

    /// <summary>Risk level assigned by the module.</summary>
    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    /// <summary>Extra information shown in the details column.</summary>
    public required string Details { get; init; }

    /// <summary>Whether cleaning this item requires administrative privileges.</summary>
    public bool RequiresRoot { get; init; }

    /// <summary>Whether the user selected the item for cleaning.</summary>
    public bool IsSelected { get; set; }
}
