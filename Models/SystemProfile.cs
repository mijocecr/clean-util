using System;

namespace CLEAN_Util.Models;

/// <summary>
/// Snapshot of the host: distribution, package manager, filesystems and
/// privilege state. Filled at startup and used to decide which modules are
/// available.
/// </summary>
public sealed record SystemProfile
{
    /// <summary>ID from /etc/os-release (for example "arch", "ubuntu").</summary>
    public string DistroId { get; init; } = "unknown";

    /// <summary>Short distribution name, suitable for the header.</summary>
    public string DistroName { get; init; } = "Linux";

    /// <summary>Pretty name from /etc/os-release.</summary>
    public string PrettyName { get; init; } = "Unknown distribution";

    /// <summary>Version ID from /etc/os-release, when present.</summary>
    public string VersionId { get; init; } = string.Empty;

    /// <summary>
    /// Package manager executable detected on PATH (pacman, apt, dnf, zypper,
    /// apk, xbps-install, eopkg, emerge, swupd, dnf5, urpmi, rpm-ostree, nix).
    /// </summary>
    public string PackageManager { get; init; } = string.Empty;

    /// <summary>Filesystem type of the root mount, when it can be detected.</summary>
    public string? RootFilesystem { get; init; }

    /// <summary>Short filesystem description shown in the UI.</summary>
    public string FilesystemSummary { get; init; } = "--";

    /// <summary>True when Btrfs snapshots were detected on the system.</summary>
    public bool HasBtrfsSnapshots { get; init; }

    /// <summary>True when the application is running with administrative privileges.</summary>
    public bool IsRoot { get; init; }

    /// <summary>True when the root filesystem is Btrfs.</summary>
    public bool IsBtrfs => string.Equals(RootFilesystem, "btrfs", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the root filesystem is ZFS.</summary>
    public bool IsZfs => string.Equals(RootFilesystem, "zfs", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a supported package manager was found.</summary>
    public bool HasPackageManager => !string.IsNullOrEmpty(PackageManager);
}
