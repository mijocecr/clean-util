using System;

namespace CLEAN_Util.Models;

/// <summary>Backend that owns a Btrfs snapshot and knows how to delete it.</summary>
public enum SnapshotBackend
{
    /// <summary>Snapshot managed by a Snapper configuration.</summary>
    Snapper,

    /// <summary>Native Btrfs snapshot outside Snapper.</summary>
    Btrfs
}

/// <summary>
/// A Btrfs snapshot that the user can review and select for deletion.
/// The size is an estimate of exclusively used bytes: shared extents with the
/// live subvolume are not counted, so it is the space that would really be
/// freed if the snapshot is removed.
/// </summary>
public sealed class BtrfsSnapshot
{
    /// <summary>Absolute path of the snapshot subvolume.</summary>
    public required string SnapshotPath { get; init; }

    /// <summary>Subvolume the snapshot was taken from (for example "@" or "@home").</summary>
    public required string SubvolumePath { get; init; }

    /// <summary>Creation time reported by Btrfs.</summary>
    public required DateTime CreatedAt { get; init; }

    /// <summary>Estimated space that would be freed by deleting the snapshot.</summary>
    public long ExclusiveBytes { get; init; }

    /// <summary>
    /// False when Btrfs cannot report an exclusive size (for example because
    /// quotas are disabled). The UI then shows "unknown" instead of "0 B".
    /// </summary>
    public bool SizeKnown { get; init; } = true;

    /// <summary>Whether the snapshot is mounted read-only.</summary>
    public bool IsReadOnly { get; init; } = true;

    /// <summary>Extra information shown in the details column.</summary>
    public required string Details { get; init; }

    /// <summary>Backend used to delete the snapshot.</summary>
    public SnapshotBackend Backend { get; init; } = SnapshotBackend.Btrfs;

    /// <summary>Snapper configuration name, when <see cref="Backend"/> is Snapper.</summary>
    public string? SnapperConfig { get; init; }

    /// <summary>Snapper snapshot number, when <see cref="Backend"/> is Snapper.</summary>
    public int? SnapperNumber { get; init; }

    /// <summary>Whether the user selected the snapshot for deletion.</summary>
    public bool IsSelected { get; set; }

    /// <summary>Creation time formatted for the table.</summary>
    public string CreatedLabel => CreatedAt.ToString("yyyy-MM-dd HH:mm");

    /// <summary>Short source label shown in the UI.</summary>
    public string SourceLabel => Backend == SnapshotBackend.Snapper ? "snapper" : "btrfs";

    /// <summary>Snapshot number for Snapper, or a fixed label for native snapshots.</summary>
    public string DisplayLabel => SnapperNumber is { } number ? $"#{number}" : "native";
}
