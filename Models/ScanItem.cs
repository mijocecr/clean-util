namespace CLEAN_Util.Models;

/// <summary>
/// A single cleanup candidate discovered by a module during a scan.
/// Scanning is read-only: an item only describes what *could* be removed.
/// </summary>
public sealed class ScanItem
{
    /// <summary>Module that produced the item (for example "apt", "journal", "btrfs").</summary>
    public required string Module { get; init; }

    /// <summary>Human-readable description shown in the UI.</summary>
    public required string Description { get; init; }

    /// <summary>Path or resource the item refers to, when applicable.</summary>
    public string? Path { get; init; }

    /// <summary>Estimated reclaimable size in bytes. Zero when unknown.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Risk level assigned by the module.</summary>
    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    /// <summary>Whether the user selected the item for cleaning.</summary>
    public bool IsSelected { get; set; }

    /// <summary>Whether the item can be cleaned automatically (false = informational).</summary>
    public bool IsCleanable { get; init; } = true;
}
