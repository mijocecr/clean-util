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
        await AddContainerCandidatesAsync(items, "docker", canUseRoot, progress, cancellationToken);
        await AddContainerCandidatesAsync(items, "podman", canUseRoot, progress, cancellationToken);
        await AddFlatpakCandidatesAsync(items, canUseRoot, progress, cancellationToken);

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

        await AddAdditionalDevelopmentCachesAsync(
            items, home, cacheHome, dataHome, canUseRoot, progress, cancellationToken);

        return items;
    }

    private static async Task AddAdditionalDevelopmentCachesAsync(
        List<ScanItem> items,
        string home,
        string cacheHome,
        string dataHome,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var caches = new (string Id, string Category, string Path, RiskLevel Risk,
            string Details, string Description)[]
        {
            ("uv-cache", "Development (uv)", Path.Combine(cacheHome, "uv"),
                RiskLevel.Safe, "Python package downloads · restored on demand",
                "Clear uv cache"),
            ("pre-commit-cache", "Development (pre-commit)", Path.Combine(cacheHome, "pre-commit"),
                RiskLevel.Safe, "Git hook environments · rebuilt on demand",
                "Clear pre-commit cache"),
            ("pnpm-store", "Development (pnpm)", Path.Combine(dataHome, "pnpm", "store"),
                RiskLevel.Safe, "pnpm content-addressable store · restored on demand",
                "Clear pnpm store"),
            ("yarn-cache", "Development (Yarn)", Path.Combine(cacheHome, "yarn"),
                RiskLevel.Safe, "Yarn package cache · restored on demand",
                "Clear Yarn cache"),
            ("bun-cache", "Development (Bun)", Path.Combine(home, ".bun", "install", "cache"),
                RiskLevel.Safe, "Bun package cache · restored on demand",
                "Clear Bun cache"),
            ("deno-cache", "Development (Deno)", Path.Combine(cacheHome, "deno"),
                RiskLevel.Safe, "Deno downloads · restored on demand",
                "Clear Deno cache"),
            ("zig-cache", "Development (Zig)", Path.Combine(cacheHome, "zig"),
                RiskLevel.Safe, "Zig compilation cache · rebuilt on demand",
                "Clear Zig cache"),
            ("gradle-cache", "Development (Gradle)", Path.Combine(home, ".gradle", "caches"),
                RiskLevel.Moderate, "Dependency and build caches · restored on the next build",
                "Clear Gradle caches"),
            ("maven-repo", "Development (Maven)", Path.Combine(home, ".m2", "repository"),
                RiskLevel.Moderate, "Downloaded artifacts · restored on the next build",
                "Clear Maven repository"),
            ("composer-cache", "Development (Composer)", Path.Combine(cacheHome, "composer"),
                RiskLevel.Safe, "PHP package downloads · restored on demand",
                "Clear Composer cache"),
            ("conda-pkgs", "Development (Conda)", Path.Combine(home, ".conda", "pkgs"),
                RiskLevel.Moderate, "Extracted Conda packages · restored on demand",
                "Clear Conda package cache"),
            ("ccache", "Development (ccache)", Path.Combine(cacheHome, "ccache"),
                RiskLevel.Safe, "Compiler cache · rebuilt on demand",
                "Clear ccache"),
            ("sccache", "Development (sccache)", Path.Combine(cacheHome, "sccache"),
                RiskLevel.Safe, "Compiler cache · rebuilt on demand",
                "Clear sccache"),
            ("rustup-downloads", "Development (rustup)", Path.Combine(home, ".rustup", "downloads"),
                RiskLevel.Safe, "Toolchain archives · restored on demand",
                "Clear rustup downloads"),
            ("go-mod-cache", "Development (Go modules)",
                Path.Combine(home, "go", "pkg", "mod", "cache", "download"),
                RiskLevel.Safe, "Module archives · restored on demand",
                "Clear Go module downloads"),
            ("playwright-browsers", "Development (Playwright)", Path.Combine(cacheHome, "ms-playwright"),
                RiskLevel.Moderate, "Browser binaries · re-downloaded when needed",
                "Clear Playwright browsers"),
            ("puppeteer-browsers", "Development (Puppeteer)", Path.Combine(cacheHome, "puppeteer"),
                RiskLevel.Moderate, "Browser binaries · re-downloaded when needed",
                "Clear Puppeteer browsers"),
            ("huggingface-cache", "Development (Hugging Face)", Path.Combine(cacheHome, "huggingface"),
                RiskLevel.Moderate, "Downloaded models and datasets · re-downloaded on demand",
                "Clear Hugging Face cache"),
            ("firefox-cache", "Browser (Firefox)", Path.Combine(cacheHome, "mozilla", "firefox"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Firefox cache"),
            ("chrome-cache", "Browser (Chrome)", Path.Combine(cacheHome, "google-chrome"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Chrome cache"),
            ("chromium-cache", "Browser (Chromium)", Path.Combine(cacheHome, "chromium"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Chromium cache"),
            ("brave-cache", "Browser (Brave)", Path.Combine(cacheHome, "BraveSoftware"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Brave cache"),
            ("edge-cache", "Browser (Edge)", Path.Combine(cacheHome, "microsoft-edge"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Edge cache"),
            ("vivaldi-cache", "Browser (Vivaldi)", Path.Combine(cacheHome, "vivaldi"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Vivaldi cache"),
            ("opera-cache", "Browser (Opera)", Path.Combine(cacheHome, "opera"),
                RiskLevel.Safe, "Web cache · rebuilt on demand · profiles are untouched",
                "Clear Opera cache"),
            ("vscode-cache", "Development (VS Code)", Path.Combine(cacheHome, "Code"),
                RiskLevel.Safe, "Editor caches · rebuilt on demand · settings are untouched",
                "Clear VS Code cache"),
            ("jetbrains-cache", "Development (JetBrains)", Path.Combine(cacheHome, "JetBrains"),
                RiskLevel.Safe, "IDE caches and indexes · rebuilt on demand",
                "Clear JetBrains caches")
        };

        foreach (var cache in caches)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await AddDeleteCandidateAsync(
                items, cache.Id, cache.Category, [cache.Path], cache.Risk, false,
                cache.Details, cache.Description, canUseRoot, progress, cancellationToken);
        }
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
        var definition = PackageManagerCatalog.GetCacheDefinition(
            manager, CommandLocator.Exists("paccache"));

        if (definition is null)
        {
            progress.Report(
                $"[INFO] {PackageManagerCatalog.GetDisplayName(manager)} has no package cache to clear.");
            return;
        }

        if (!canUseRoot)
        {
            progress.Report(
                $"[WARN] Skipping {definition.DisplayName} cache: administrator privileges are not available.");
            return;
        }

        CleanupAction action = definition.CacheCommand is null
            ? new DeleteContentsAction(
                definition.CachePaths,
                asRoot: true,
                $"Clear the {definition.DisplayName} cache")
            : new CommandAction(
                definition.CacheCommand,
                asRoot: true,
                definition.CachePaths,
                $"Run: {definition.CacheCommand}");

        var lockStatus = await PackageManagerLock.CheckAsync(manager, cancellationToken);

        string? status = lockStatus.State switch
        {
            PackageManagerLockState.Busy =>
                $"Package manager busy: {lockStatus.Reason}",
            PackageManagerLockState.Unknown =>
                "Package manager state could not be verified.",
            _ => null
        };

        if (lockStatus.IsBusy)
        {
            progress.Report(
                $"[WARN] {lockStatus.Reason} The cache item will be skipped if it is still busy at cleanup time.");
        }

        string target = string.Join(
            " + ", definition.CachePaths.Select(DisplayPath));

        await AddCandidateAsync(
            items,
            $"pkg-cache-{manager}",
            $"Package cache ({definition.DisplayName})",
            target,
            RiskLevel.Moderate,
            requiresRoot: true,
            definition.Details,
            action,
            progress,
            cancellationToken,
            packageManager: manager,
            status: status);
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

    private static async Task AddContainerCandidatesAsync(
        List<ScanItem> items,
        string engine,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists(engine))
        {
            return;
        }

        string displayName = engine == "docker" ? "Docker" : "Podman";
        progress.Report($"[INFO] Checking unused {displayName} objects...");

        var access = await ContainerEngineService.DetectAsync(
            engine, canUseRoot, progress, cancellationToken);

        if (!access.Available)
        {
            progress.Report($"[WARN] Skipping {displayName}: {access.Message}");
            return;
        }

        var containers = await ContainerEngineService.ListStoppedContainersAsync(
            access, progress, cancellationToken);

        foreach (var container in containers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string metadataDirectory =
                ContainerEngineService.GetContainerDirectory(access, container.Id);
            string command = $"{engine} rm {ShellHelper.Quote(container.Id)}";

            var paths = new List<string>();
            if (Directory.Exists(metadataDirectory))
            {
                paths.Add(metadataDirectory);
            }

            if (container.UpperDirectory is { } upperDirectory)
            {
                paths.Add(upperDirectory);
            }

            if (paths.Count == 0)
            {
                paths.Add(access.RootDirectory);
            }

            var action = new CommandAction(
                command,
                access.AsRoot,
                paths,
                $"Remove stopped container {container.Name}",
                previewPaths: paths);

            await AddCandidateAsync(
                items,
                $"{engine}-container-{container.Id}",
                $"{displayName} (container)",
                $"{container.Name} ({ShortContainerId(container.Id)})",
                RiskLevel.Moderate,
                requiresRoot: access.AsRoot,
                $"{container.Status} · {container.Image}",
                action,
                progress,
                cancellationToken);
        }

        var images = await ContainerEngineService.ListDanglingImagesAsync(
            access, progress, cancellationToken);

        foreach (var image in images)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long estimated = HumanSize.Parse(image.SizeText);
            if (estimated <= 0)
            {
                continue;
            }

            string shortId = ShortContainerId(image.Id);
            string command = $"{engine} rmi {ShellHelper.Quote(image.Id)}";

            var action = new CommandAction(
                command,
                access.AsRoot,
                [access.RootDirectory],
                $"Remove dangling {displayName} image {shortId}");

            await AddCandidateAsync(
                items,
                $"{engine}-image-{shortId}",
                $"{displayName} (dangling image)",
                shortId,
                RiskLevel.Safe,
                requiresRoot: access.AsRoot,
                "Untagged image · shared layers can reduce the freed space",
                action,
                progress,
                cancellationToken,
                estimatedBytes: estimated);
        }

        var buildCache = await ContainerEngineService.GetBuildCacheAsync(
            access, progress, cancellationToken);

        if (buildCache is { ReclaimableBytes: > 0 })
        {
            var action = new CommandAction(
                $"{engine} builder prune -f",
                access.AsRoot,
                [access.RootDirectory],
                $"Remove unused {displayName} build cache");

            await AddCandidateAsync(
                items,
                $"{engine}-build-cache",
                $"{displayName} (build cache)",
                "unused build cache",
                RiskLevel.Safe,
                requiresRoot: access.AsRoot,
                "Rebuilt on demand · active builds are not touched",
                action,
                progress,
                cancellationToken,
                estimatedBytes: buildCache.ReclaimableBytes);
        }

        var volumes = await ContainerEngineService.ListAnonymousUnusedVolumesAsync(
            access, progress, cancellationToken);

        foreach (var volume in volumes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string directory = Path.GetDirectoryName(volume.Mountpoint) ?? volume.Mountpoint;
            string shortId = ShortContainerId(volume.Name);
            string command = $"{engine} volume rm {ShellHelper.Quote(volume.Name)}";

            var action = new CommandAction(
                command,
                access.AsRoot,
                [directory],
                $"Remove anonymous {displayName} volume {shortId}",
                previewPaths: [directory]);

            await AddCandidateAsync(
                items,
                $"{engine}-volume-{shortId}",
                $"{displayName} (volume)",
                $"anonymous volume {shortId}",
                RiskLevel.Advanced,
                requiresRoot: access.AsRoot,
                "Anonymous unused volume · may contain data",
                action,
                progress,
                cancellationToken);
        }
    }

    private static async Task AddFlatpakCandidatesAsync(
        List<ScanItem> items,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists("flatpak"))
        {
            return;
        }

        progress.Report("[INFO] Checking unused Flatpak runtimes...");
        var installations = await FlatpakService.ListUnusedRuntimesAsync(
            canUseRoot, progress, cancellationToken);

        foreach (var installation in installations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var action = new CommandAction(
                installation.UninstallCommand,
                installation.AsRoot,
                [installation.RootDirectory],
                $"Remove unused Flatpak runtimes ({installation.DisplayName})");

            await AddCandidateAsync(
                items,
                $"flatpak-unused-{installation.Installation}",
                "Flatpak (unused runtimes)",
                $"{installation.DisplayName} installation",
                RiskLevel.Safe,
                requiresRoot: installation.AsRoot,
                $"{installation.Runtimes.Count} unused runtime(s) · " +
                "re-downloaded if an app needs them",
                action,
                progress,
                cancellationToken,
                estimatedBytes: installation.EstimatedBytes);
        }
    }

    private static string ShortContainerId(string id)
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
        long? estimatedBytes = null,
        string? packageManager = null,
        string? status = null)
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

        long size;
        bool measured = true;
        string? failureReason = null;

        if (estimatedBytes is { } knownSize)
        {
            size = knownSize;
        }
        else
        {
            var measurement = await SizeProbe.MeasureAsync(
                measurementPaths, requiresRoot, cancellationToken);
            size = measurement.Bytes;
            measured = measurement.Measured;
            failureReason = measurement.FailureReason;
        }

        if (size <= 0)
        {
            if (!measured)
            {
                progress.Report(
                    $"[WARN] {category} ({id}): {failureReason ?? "measurement failed"}; " +
                    "candidate omitted because its size could not be determined.");
            }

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
            PackageManager = packageManager,
            Status = status,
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
