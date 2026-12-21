using System;
using System.Collections.Generic;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Describes how to clear the package cache of one distribution family. The
/// command is a fixed string chosen during the scan; cache paths are also used
/// to measure how much space the action can recover.
/// </summary>
public sealed record PackageCacheDefinition(
    string Manager,
    string DisplayName,
    IReadOnlyList<string> CachePaths,
    string? CacheCommand,
    string Details);

/// <summary>
/// How to decide whether a package manager is using its database or cache.
/// Marker files exist only while the manager runs. Advisory lock files may
/// exist permanently, so they must be probed through the kernel lock table
/// instead of <see cref="System.IO.File.Exists"/>.
/// </summary>
public sealed record PackageManagerLockDefinition(
    IReadOnlyList<string> BusyMarkers,
    IReadOnlyList<string> AdvisoryLockFiles,
    IReadOnlyList<string> ProcessNames);

/// <summary>
/// Package-manager support table. Detection is based on the executable found
/// on PATH, so derivatives (Linux Mint, Pop!_OS, CachyOS, Rocky, Bazzite...)
/// work without hard-coding distribution names.
/// </summary>
public static class PackageManagerCatalog
{
    /// <summary>
    /// Order matters when several tools are installed. Image-based systems and
    /// immutable distributions are detected before the generic managers.
    /// </summary>
    public static readonly IReadOnlyList<string> DetectionOrder =
    [
        "rpm-ostree",
        "apk",
        "xbps-install",
        "eopkg",
        "emerge",
        "swupd",
        "pacman",
        "apt",
        "dnf5",
        "dnf",
        "zypper",
        "urpmi",
        "nix"
    ];

    /// <summary>
    /// Returns the cache definition for a detected executable, or null when
    /// the package manager has no package cache to clean (for example Nix).
    /// </summary>
    public static PackageCacheDefinition? GetCacheDefinition(
        string executable,
        bool paccacheAvailable = false)
    {
        return executable switch
        {
            "rpm-ostree" => new PackageCacheDefinition(
                executable,
                "rpm-ostree",
                ["/var/cache/rpm-ostree"],
                "rpm-ostree cleanup -m",
                "Cached repository metadata · regenerated on demand"),

            "apk" => new PackageCacheDefinition(
                executable,
                "apk",
                ["/var/cache/apk"],
                "apk cache clean",
                "Cached APK archives"),

            "xbps-install" => new PackageCacheDefinition(
                executable,
                "xbps",
                ["/var/cache/xbps"],
                "xbps-remove -O",
                "Cached XBPS packages"),

            "eopkg" => new PackageCacheDefinition(
                executable,
                "eopkg",
                ["/var/cache/eopkg"],
                "eopkg clean -y",
                "Cached eopkg packages"),

            "emerge" => new PackageCacheDefinition(
                executable,
                "Portage",
                ["/var/cache/distfiles"],
                null,
                "Portage source cache · downloaded again on demand"),

            "swupd" => new PackageCacheDefinition(
                executable,
                "swupd",
                ["/var/lib/swupd"],
                "swupd clean --all",
                "Cached Clear Linux content"),

            "pacman" => new PackageCacheDefinition(
                executable,
                "pacman",
                ["/var/cache/pacman/pkg"],
                paccacheAvailable
                    ? "paccache -r -k 0"
                    : "pacman -Scc --noconfirm",
                paccacheAvailable
                    ? "Cached archives · removes all cached package versions"
                    : "Cached archives · removes the complete package cache"),

            "apt" => new PackageCacheDefinition(
                executable,
                "apt",
                ["/var/cache/apt/archives"],
                "apt-get clean",
                "Cached .deb archives"),

            "dnf5" => new PackageCacheDefinition(
                executable,
                "dnf5",
                ["/var/cache/libdnf5", "/var/cache/dnf"],
                "dnf5 -y clean packages",
                "Cached RPM archives"),

            "dnf" => new PackageCacheDefinition(
                executable,
                "dnf",
                ["/var/cache/dnf", "/var/cache/libdnf5"],
                "dnf -y clean packages",
                "Cached RPM archives"),

            "zypper" => new PackageCacheDefinition(
                executable,
                "zypper",
                ["/var/cache/zypp/packages"],
                "zypper --non-interactive clean --packages",
                "Cached RPM archives"),

            "urpmi" => new PackageCacheDefinition(
                executable,
                "urpmi",
                ["/var/cache/urpmi/rpms"],
                "urpmi --clean",
                "Cached RPM archives"),

            _ => null
        };
    }

    /// <summary>
    /// Lock probe for each supported manager. It only lists mechanisms that can
    /// be verified on a real system:
    /// <list type="bullet">
    /// <item>pacman creates <c>/var/lib/pacman/db.lck</c> while holding the
    /// database and deletes it on exit.</item>
    /// <item>apt/dpkg lock files always exist; the kernel lock table tells
    /// whether a process actually holds one.</item>
    /// <item>rpm-based managers use the rpm transaction lock. zypper also
    /// writes <c>/run/zypp.pid</c> during a transaction.</item>
    /// <item>For managers without a documented, stable lock path the probe
    /// relies on the running process name instead of guessing a file.</item>
    /// </list>
    /// </summary>
    public static PackageManagerLockDefinition? GetLockDefinition(string executable) =>
        executable switch
        {
            "rpm-ostree" => new PackageManagerLockDefinition(
                [],
                [],
                ["rpm-ostree"]),

            "apk" => new PackageManagerLockDefinition(
                [],
                ["/var/lib/apk/db/lock"],
                ["apk"]),

            "xbps-install" => new PackageManagerLockDefinition(
                [],
                [],
                [
                    "xbps-install",
                    "xbps-remove",
                    "xbps-pkgdb",
                    "xbps-reconfigure",
                    "xbps-alternatives"
                ]),

            "eopkg" => new PackageManagerLockDefinition(
                [],
                [],
                ["eopkg"]),

            "emerge" => new PackageManagerLockDefinition(
                [],
                [],
                ["emerge", "ebuild"]),

            "swupd" => new PackageManagerLockDefinition(
                [],
                [],
                ["swupd"]),

            "pacman" => new PackageManagerLockDefinition(
                ["/var/lib/pacman/db.lck"],
                [],
                ["pacman"]),

            "apt" => new PackageManagerLockDefinition(
                [],
                [
                    "/var/lib/dpkg/lock-frontend",
                    "/var/lib/dpkg/lock",
                    "/var/lib/apt/lists/lock",
                    "/var/cache/apt/archives/lock"
                ],
                ["apt", "apt-get", "dpkg", "aptitude", "unattended-upgrades"]),

            "dnf5" or "dnf" => new PackageManagerLockDefinition(
                [],
                RpmLockFiles,
                ["dnf", "dnf5", "microdnf", "rpm"]),

            "zypper" => new PackageManagerLockDefinition(
                ["/run/zypp.pid", "/var/run/zypp.pid"],
                RpmLockFiles,
                ["zypper", "rpm"]),

            "urpmi" => new PackageManagerLockDefinition(
                [],
                RpmLockFiles,
                ["urpmi", "urpme", "rpm"]),

            "nix" => new PackageManagerLockDefinition(
                [],
                [],
                ["nix", "nix-store", "nix-build"]),

            _ => null
        };

    private static readonly IReadOnlyList<string> RpmLockFiles =
    [
        "/var/lib/rpm/.rpm.lock",
        "/usr/lib/sysimage/rpm/.rpm.lock"
    ];

    /// <summary>Friendly name for the dashboard and log messages.</summary>
    public static string GetDisplayName(string executable) =>
        GetCacheDefinition(executable)?.DisplayName ??
        (executable == "nix" ? "Nix" : executable);
}
