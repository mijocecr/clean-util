using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;

namespace CLEAN_Util.Services;

/// <summary>
/// Read-only cleanup scan. Every candidate is measured on the real filesystem
/// and captures the exact action that would be executed later.
/// </summary>
public static class CleanupScanner
{
    public static async Task<List<ScanItem>> ScanAsync(
        SystemProfile profile,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var items = new List<ScanItem>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string cacheHome = GetXdgDirectory("XDG_CACHE_HOME", Path.Combine(home, ".cache"));
        string dataHome = GetXdgDirectory("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
        string cargoHome = GetXdgDirectory("CARGO_HOME", Path.Combine(home, ".cargo"));
        string nugetHome = GetXdgDirectory("NUGET_PACKAGES", Path.Combine(home, ".nuget", "packages"));

        await AddPackageCacheAsync(items, profile, canUseRoot, progress, cancellationToken);
        await AddJournalAsync(items, canUseRoot, progress, cancellationToken);
        await AddCoredumpsAsync(items, canUseRoot, progress, cancellationToken);
        await AddSnapCandidatesAsync(items, canUseRoot, progress, cancellationToken);
        await AddDockerCandidatesAsync(items, canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "xdg-thumbnails", "User cache (XDG)",
            [Path.Combine(cacheHome, "thumbnails")],
            RiskLevel.Safe, false,
            "Regenerable thumbnails",
            "Clear thumbnail cache",
            canUseRoot, progress, cancellationToken);

        string trash = Path.Combine(dataHome, "Trash");

        await AddDeleteCandidateAsync(
            items, "trash", "Trash",
            [
                Path.Combine(trash, "files"),
                Path.Combine(trash, "info"),
                Path.Combine(trash, "expunged")
            ],
            RiskLevel.Advanced, false,
            "Files waiting in the trash · permanent deletion",
            "Empty the trash",
            canUseRoot, progress, cancellationToken,
            displayPath: trash);

        await AddDeleteCandidateAsync(
            items, "pip-cache", "Development (pip)",
            [Path.Combine(cacheHome, "pip")],
            RiskLevel.Safe, false,
            "Python downloads · restored on demand",
            "Clear pip cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "npm-cache", "Development (npm)",
            [Path.Combine(home, ".npm", "_cacache")],
            RiskLevel.Safe, false,
            "npm package cache · restored on demand",
            "Clear npm cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "go-build", "Development (Go)",
            [Path.Combine(cacheHome, "go-build")],
            RiskLevel.Safe, false,
            "Go build cache · rebuilt on demand",
            "Clear Go build cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "cargo-cache", "Development (Cargo)",
            [Path.Combine(cargoHome, "registry", "cache")],
            RiskLevel.Moderate, false,
            "Crate downloads · restored on next build",
            "Clear Cargo cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "nuget-cache", "Development (.NET/NuGet)",
            [nugetHome],
            RiskLevel.Moderate, false,
            "Restored on the next build · may be large",
            "Clear NuGet package cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "yay-cache", "AUR helper (yay)",
            [Path.Combine(cacheHome, "yay")],
            RiskLevel.Safe, false,
            "AUR build cache · rebuilt on demand",
            "Clear yay cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "paru-cache", "AUR helper (paru)",
            [Path.Combine(cacheHome, "paru")],
            RiskLevel.Safe, false,
            "AUR build cache · rebuilt on demand",
            "Clear paru cache",
            canUseRoot, progress, cancellationToken);

        await AddDeleteCandidateAsync(
            items, "electron-cache", "Development (Electron)",
            [Path.Combine(cacheHome, "electron")],
            RiskLevel.Safe, false,
            "Downloaded Electron binaries · restored on demand",
            "Clear Electron cache",
            canUseRoot, progress, cancellationToken);

        return items;
    }

    private static string GetXdgDirectory(string variable, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value))
        {
            return fallback;
        }

        string trimmed = value.TrimEnd(Path.DirectorySeparatorChar);
        return trimmed.Length > 0 ? trimmed : fallback;
    }

    private static async Task AddPackageCacheAsync(
        List<ScanItem> items,
        SystemProfile profile,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!profile.HasPackageManager)
        {
            return;
        }

        string manager = profile.PackageManager;
        string? path = manager switch
        {
            "pacman" => "/var/cache/pacman/pkg",
            "apt" => "/var/cache/apt/archives",
            "dnf" => "/var/cache/dnf",
            "zypper" => "/var/cache/zypp/packages",
            _ => null
        };

        if (path is null)
        {
            return;
        }

        string command;
        string details;

        switch (manager)
        {
            case "pacman" when CommandLocator.Exists("paccache"):
                command = "paccache -r";
                details = "Cached archives · keeps the 3 newest versions";
                break;

            case "pacman":
                command = "pacman -Sc --noconfirm";
                details = "Cached archives · removes uninstalled versions";
                break;

            case "apt":
                command = "apt-get clean";
                details = "Cached .deb archives";
                break;

            case "dnf":
                command = "dnf -y clean packages";
                details = "Cached RPM archives";
                break;

            default:
                command = "zypper --non-interactive clean --all";
                details = "Cached RPM archives";
                break;
        }

        await AddCommandCandidateAsync(
            items, $"pkg-cache-{manager}", $"Package cache ({manager})", path,
            RiskLevel.Moderate, true, details, command, path,
            canUseRoot, progress, cancellationToken);
    }

    private static async Task AddJournalAsync(
        List<ScanItem> items,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists("journalctl"))
        {
            return;
        }

        await AddCommandCandidateAsync(
            items, "journald-logs", "Systemd journal", "/var/log/journal",
            RiskLevel.Moderate, true,
            "Archived logs older than 14 days",
            "journalctl --vacuum-time=14d", "/var/log/journal",
            canUseRoot, progress, cancellationToken);
    }

    private static async Task AddCoredumpsAsync(
        List<ScanItem> items,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists("coredumpctl"))
        {
            return;
        }

        await AddCommandCandidateAsync(
            items, "coredumps", "Coredumps", "/var/lib/systemd/coredump",
            RiskLevel.Moderate, true,
            "Coredumps older than 7 days",
            "coredumpctl --vacuum-time=7d", "/var/lib/systemd/coredump",
            canUseRoot, progress, cancellationToken);
    }

    private static async Task AddSnapCandidatesAsync(
        List<ScanItem> items,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists("snap"))
        {
            return;
        }

        if (!canUseRoot)
        {
            progress.Report("[WARN] Skipping Snap revisions: administrator privileges are not available.");
            return;
        }

        progress.Report("[INFO] Checking disabled Snap revisions...");
        var revisions = await SnapService.ListDisabledRevisionsAsync(progress, cancellationToken);

        foreach (var revision in revisions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!SnapService.IsSafeSnapName(revision.Name) || revision.Revision <= 0)
            {
                continue;
            }

            string revisionFile =
                $"/var/lib/snapd/snaps/{revision.Name}_{revision.Revision}.snap";

            string command =
                $"snap remove {ShellHelper.Quote(revision.Name)} " +
                $"--revision {revision.Revision}";

            var action = new CommandAction(
                command,
                asRoot: true,
                [revisionFile],
                $"Remove disabled Snap revision {revision.Name} (rev {revision.Revision})",
                previewPaths: [revisionFile]);

            await AddCandidateAsync(
                items,
                $"snap-{revision.Name}-{revision.Revision}",
                $"Snap ({revision.Name})",
                $"{revision.Name} rev {revision.Revision}",
                RiskLevel.Moderate,
                requiresRoot: true,
                $"{revision.Version} · disabled revision · rollback copy",
                action,
                progress,
                cancellationToken);
        }
    }

    private static async Task AddDockerCandidatesAsync(
        List<ScanItem> items,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists("docker"))
        {
            return;
        }

        progress.Report("[INFO] Checking unused Docker objects...");
        var access = await DockerService.DetectAsync(canUseRoot, progress, cancellationToken);

        if (!access.Available)
        {
            progress.Report($"[WARN] Skipping Docker: {access.Message}");
            return;
        }

        var containers = await DockerService.ListStoppedContainersAsync(
            access, progress, cancellationToken);

        foreach (var container in containers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string directory = Path.Combine(
                access.RootDirectory, "containers", container.Id);
            string command = $"docker rm {ShellHelper.Quote(container.Id)}";

            var action = new CommandAction(
                command,
                access.AsRoot,
                [directory],
                $"Remove stopped container {container.Name}",
                previewPaths: [directory]);

            await AddCandidateAsync(
                items,
                $"docker-container-{container.Id}",
                "Docker (container)",
                $"{container.Name} ({ShortDockerId(container.Id)})",
                RiskLevel.Moderate,
                requiresRoot: access.AsRoot,
                $"{container.Status} · {container.Image}",
                action,
                progress,
                cancellationToken);
        }

        var images = await DockerService.ListDanglingImagesAsync(
            access, progress, cancellationToken);

        foreach (var image in images)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long estimated = HumanSize.Parse(image.SizeText);
            if (estimated <= 0)
            {
                continue;
            }

            string shortId = ShortDockerId(image.Id);
            string command = $"docker rmi {ShellHelper.Quote(image.Id)}";

            var action = new CommandAction(
                command,
                access.AsRoot,
                [access.RootDirectory],
                $"Remove dangling Docker image {shortId}");

            await AddCandidateAsync(
                items,
                $"docker-image-{shortId}",
                "Docker (dangling image)",
                shortId,
                RiskLevel.Safe,
                requiresRoot: access.AsRoot,
                "Untagged image · shared layers can reduce the freed space",
                action,
                progress,
                cancellationToken,
                estimatedBytes: estimated);
        }

        var buildCache = await DockerService.GetBuildCacheAsync(
            access, progress, cancellationToken);

        if (buildCache is { ReclaimableBytes: > 0 })
        {
            var action = new CommandAction(
                "docker builder prune -f",
                access.AsRoot,
                [access.RootDirectory],
                "Remove unused Docker build cache");

            await AddCandidateAsync(
                items,
                "docker-build-cache",
                "Docker (build cache)",
                "unused build cache",
                RiskLevel.Safe,
                requiresRoot: access.AsRoot,
                "Rebuilt on demand · active builds are not touched",
                action,
                progress,
                cancellationToken,
                estimatedBytes: buildCache.ReclaimableBytes);
        }

        var volumes = await DockerService.ListAnonymousUnusedVolumesAsync(
            access, progress, cancellationToken);

        foreach (var volume in volumes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string directory = Path.GetDirectoryName(volume.Mountpoint) ?? volume.Mountpoint;
            string shortId = ShortDockerId(volume.Name);
            string command = $"docker volume rm {ShellHelper.Quote(volume.Name)}";

            var action = new CommandAction(
                command,
                access.AsRoot,
                [directory],
                $"Remove anonymous Docker volume {shortId}",
                previewPaths: [directory]);

            await AddCandidateAsync(
                items,
                $"docker-volume-{shortId}",
                "Docker (volume)",
                $"anonymous volume {shortId}",
                RiskLevel.Advanced,
                requiresRoot: access.AsRoot,
                "Anonymous unused volume · may contain data",
                action,
                progress,
                cancellationToken);
        }
    }

    private static string ShortDockerId(string id)
    {
        const string prefix = "sha256:";
        string value = id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? id[prefix.Length..]
            : id;

        return value.Length <= 12 ? value : value[..12];
    }

    private static Task AddCommandCandidateAsync(
        List<ScanItem> items,
        string id,
        string category,
        string path,
        RiskLevel risk,
        bool requiresRoot,
        string details,
        string command,
        string measurementPath,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (requiresRoot && !canUseRoot)
        {
            progress.Report($"[WARN] Skipping {category}: administrator privileges are not available.");
            return Task.CompletedTask;
        }

        var action = new CommandAction(
            command,
            requiresRoot,
            [measurementPath],
            $"Run: {command}");

        return AddCandidateAsync(
            items, id, category, path, risk, requiresRoot, details, action,
            progress, cancellationToken);
    }

    private static Task AddDeleteCandidateAsync(
        List<ScanItem> items,
        string id,
        string category,
        IReadOnlyList<string> paths,
        RiskLevel risk,
        bool requiresRoot,
        string details,
        string description,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken,
        string? displayPath = null)
    {
        if (requiresRoot && !canUseRoot)
        {
            progress.Report($"[WARN] Skipping {category}: administrator privileges are not available.");
            return Task.CompletedTask;
        }

        var action = new DeleteContentsAction(paths, requiresRoot, description);
        string target = displayPath ?? string.Join(" + ", paths.Select(DisplayPath));

        return AddCandidateAsync(
            items, id, category, target, risk, requiresRoot, details, action,
            progress, cancellationToken);
    }

    private static async Task AddCandidateAsync(
        List<ScanItem> items,
        string id,
        string category,
        string displayTarget,
        RiskLevel risk,
        bool requiresRoot,
        string details,
        CleanupAction action,
        IProgress<string> progress,
        CancellationToken cancellationToken,
        long? estimatedBytes = null)
    {
        // Root-only targets (Docker storage, system caches) may be impossible
        // to stat as the current user. Let the root measurement decide instead
        // of discarding the candidate up front.
        var measurementPaths = requiresRoot
            ? action.MeasurementPaths
            : action.MeasurementPaths
                .Where(path => Directory.Exists(path) || File.Exists(path))
                .ToList();

        if (measurementPaths.Count == 0)
        {
            return;
        }

        long size = estimatedBytes ??
                    await SizeProbe.GetSizeAsync(
                        measurementPaths, requiresRoot, cancellationToken);

        if (size <= 0)
        {
            return;
        }

        items.Add(new ScanItem
        {
            Id = id,
            Category = category,
            TargetPathOrCommand = displayTarget,
            EstimatedBytes = size,
            Risk = risk,
            Details = details,
            RequiresRoot = requiresRoot,
            Action = action
        });

        progress.Report(
            $"[INFO] {category}: {ByteFormatter.Format(size)} ({displayTarget})");
    }

    internal static string DisplayPath(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (string.Equals(path, home, StringComparison.Ordinal))
        {
            return "~";
        }

        return path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? "~" + path[home.Length..]
            : path;
    }
}
