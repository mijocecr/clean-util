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
                paccacheAvailable ? "paccache -r" : "pacman -Sc --noconfirm",
                paccacheAvailable
                    ? "Cached archives · keeps the 3 newest versions"
                    : "Cached archives · removes uninstalled versions"),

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
                "zypper --non-interactive clean --all",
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

    /// <summary>Friendly name for the dashboard and log messages.</summary>
    public static string GetDisplayName(string executable) =>
        GetCacheDefinition(executable)?.DisplayName ??
        (executable == "nix" ? "Nix" : executable);
}
