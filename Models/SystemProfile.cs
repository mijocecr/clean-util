using System;

namespace CLEAN_Util.Models;

/// <summary>
/// Snapshot of the host: distribution, package manager and filesystems.
/// Filled once at startup and used to decide which modules are available.
/// </summary>
public sealed class SystemProfile
{
    /// <summary>ID from /etc/os-release (for example "arch", "ubuntu").</summary>
    public string DistroId { get; init; } = "unknown";

    /// <summary>Pretty name from /etc/os-release.</summary>
    public string PrettyName { get; init; } = "Unknown distribution";

    /// <summary>Version ID from /etc/os-release, when present.</summary>
    public string VersionId { get; init; } = string.Empty;

    /// <summary>Package manager executable detected on PATH (pacman, apt, dnf, zypper).</summary>
    public string PackageManager { get; init; } = string.Empty;

    /// <summary>Filesystem type of the root mount, when it can be detected.</summary>
    public string? RootFilesystem { get; init; }

    /// <summary>True when the root filesystem is Btrfs.</summary>
    public bool IsBtrfs => string.Equals(RootFilesystem, "btrfs", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the root filesystem is ZFS.</summary>
    public bool IsZfs => string.Equals(RootFilesystem, "zfs", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a supported package manager was found.</summary>
    public bool HasPackageManager => !string.IsNullOrEmpty(PackageManager);
}
