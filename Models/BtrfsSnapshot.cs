using System;

namespace CLEAN_Util.Models;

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

    /// <summary>Whether the snapshot is mounted read-only.</summary>
    public bool IsReadOnly { get; init; } = true;

    /// <summary>Extra information shown in the details column.</summary>
    public required string Details { get; init; }

    /// <summary>Whether the user selected the snapshot for deletion.</summary>
    public bool IsSelected { get; set; }

    /// <summary>Creation time formatted for the table.</summary>
    public string CreatedLabel => CreatedAt.ToString("yyyy-MM-dd HH:mm");
}
