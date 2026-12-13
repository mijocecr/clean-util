using System;

namespace CLEAN_Util.Models;

/// <summary>
/// Read-only description of the mount that backs the root of the filesystem.
/// It is filled from /proc/self/mounts and never changes the system.
/// </summary>
public sealed record RootMountInfo
{
    /// <summary>Device, dataset or pseudo-filesystem reported as the source.</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>Filesystem type reported by the kernel (btrfs, ext4, zfs...).</summary>
    public string FileSystem { get; init; } = string.Empty;

    /// <summary>Mount point, normally "/" for the root mount.</summary>
    public string MountPoint { get; init; } = "/";

    /// <summary>Comma-separated mount options from /proc/self/mounts.</summary>
    public string Options { get; init; } = string.Empty;

    /// <summary>Btrfs subvolume mounted as root, when the kernel reports one.</summary>
    public string? Subvolume
    {
        get
        {
            foreach (var option in Options.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (option.StartsWith("subvol=", StringComparison.Ordinal))
                {
                    var value = option["subvol=".Length..];
                    return value.Length == 0 ? null : value;
                }
            }

            return null;
        }
    }

    /// <summary>True when a mount entry with a filesystem type could be read.</summary>
    public bool IsAvailable => !string.IsNullOrWhiteSpace(FileSystem);

    /// <summary>Placeholder used when the mount cannot be resolved.</summary>
    public static RootMountInfo Unavailable { get; } = new();
}
