using System;

namespace CLEAN_Util.Models;

/// <summary>
/// Read-only snapshot of the space reported by the filesystem that hosts the
/// system disk. Used by the dashboard graph; it never triggers a cleanup.
/// </summary>
public sealed record DiskUsage
{
    /// <summary>Total size reported by the filesystem, in bytes.</summary>
    public long TotalBytes { get; init; }

    /// <summary>Space available to unprivileged users, in bytes.</summary>
    public long FreeBytes { get; init; }

    /// <summary>Space in use, clamped so a bad reading never goes negative.</summary>
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);

    /// <summary>Used space as a 0..100 percentage.</summary>
    public double UsedPercent =>
        TotalBytes <= 0 ? 0 : Math.Clamp(UsedBytes * 100d / TotalBytes, 0, 100);

    /// <summary>True when the filesystem returned a usable size.</summary>
    public bool IsAvailable => TotalBytes > 0;

    /// <summary>Placeholder used when the filesystem cannot be read.</summary>
    public static DiskUsage Unavailable { get; } = new();

    /// <summary>Builds a snapshot from raw byte counts, ignoring invalid values.</summary>
    public static DiskUsage From(long totalBytes, long freeBytes) =>
        totalBytes <= 0
            ? Unavailable
            : new DiskUsage
            {
                TotalBytes = totalBytes,
                FreeBytes = Math.Clamp(freeBytes, 0, totalBytes)
            };
}
