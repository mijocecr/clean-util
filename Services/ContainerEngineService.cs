using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;

namespace CLEAN_Util.Services;

/// <summary>Whether a container engine is usable and which privilege mode to use.</summary>
public sealed record ContainerAccess(
    string Engine,
    bool Available,
    bool AsRoot,
    string RootDirectory,
    string Message);

public sealed record ContainerInfo(
    string Id,
    string Name,
    string Status,
    string Image,
    string? UpperDirectory = null);

public sealed record ContainerImage(string Id, string SizeText);

public sealed record ContainerVolume(string Name, string Mountpoint);

public sealed record ContainerSystemDfEntry(
    string Type,
    string ReclaimableText,
    long ReclaimableBytes);

/// <summary>
/// Read-only Docker and Podman discovery. It only reports objects the engine
/// itself considers unused: stopped containers, dangling images, anonymous
/// unused volumes and build cache. Running containers, tagged images and named
/// volumes are never offered.
/// </summary>
public static class ContainerEngineService
{
    public static async Task<ContainerAccess> DetectAsync(
        string engine,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        string displayName = DisplayName(engine);

        if (!CommandLocator.Exists(engine))
        {
            return new ContainerAccess(
                engine, false, false, string.Empty,
                $"the {engine} CLI is not installed.");
        }

        var userInfo = await RunAsync(
            RootDirectoryCommand(engine), asRoot: false, 15_000, cancellationToken);

        bool userWorks = userInfo.ExitCode == 0 &&
                         !string.IsNullOrWhiteSpace(userInfo.Stdout);
        bool asRoot = false;

        if (!userWorks)
        {
            if (!canUseRoot)
            {
                return new ContainerAccess(
                    engine, false, false, string.Empty,
                    $"the {displayName} daemon is not accessible and sudo is unavailable.");
            }

            var rootInfo = await RunAsync(
                RootDirectoryCommand(engine), asRoot: true, 15_000, cancellationToken);

            if (rootInfo.ExitCode != 0 || string.IsNullOrWhiteSpace(rootInfo.Stdout))
            {
                return new ContainerAccess(
                    engine, false, false, string.Empty,
                    FirstError(rootInfo.Stderr, rootInfo.Stdout));
            }

            asRoot = true;
        }

        var rootDirectory = await RunAsync(
            RootDirectoryCommand(engine), asRoot, 15_000, cancellationToken);

        string dataRoot = rootDirectory.ExitCode == 0
            ? rootDirectory.Stdout.Trim()
            : DefaultRootDirectory(engine, asRoot);

        if (!Path.IsPathRooted(dataRoot))
        {
            dataRoot = DefaultRootDirectory(engine, asRoot);
        }

        // Rootful storage is root-owned. If sudo is not available, measuring
        // and cleaning it safely is not possible.
        if (userWorks && !canUseRoot && !IsUnderHome(dataRoot))
        {
            return new ContainerAccess(
                engine, false, false, dataRoot,
                $"rootful {displayName} requires sudo for a safe, measurable cleanup.");
        }

        // If the user can talk to a root-owned engine, use sudo for both
        // commands and measurements so the freed bytes stay measurable.
        if (userWorks && canUseRoot && !IsUnderHome(dataRoot))
        {
            var rootCheck = await RunAsync(
                RootDirectoryCommand(engine), asRoot: true, 15_000, cancellationToken);

            if (rootCheck.ExitCode == 0)
            {
                asRoot = true;
            }
            else
            {
                progress.Report(
                    $"[WARN] {displayName} is not available through sudo; " +
                    "skipping it to keep the cleanup measurable.");
                return new ContainerAccess(
                    engine, false, false, dataRoot,
                    $"rootful {displayName} is not available through sudo.");
            }
        }

        string mode = asRoot ? "as root" : "as the current user";
        progress.Report($"[INFO] {displayName} available {mode} (data: {dataRoot}).");

        return new ContainerAccess(
            engine, true, asRoot, dataRoot, $"{displayName} is available.");
    }

    public static async Task<List<ContainerInfo>> ListStoppedContainersAsync(
        ContainerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        string command =
            $"LC_ALL=C {access.Engine} ps -a --no-trunc " +
            $"{StoppedContainerFilter(access.Engine)} " +
            "--format '{{.ID}}\t{{.Names}}\t{{.Status}}\t{{.Image}}'";

        var result = await RunAsync(
            command, access.AsRoot, 30_000, cancellationToken);
        var containers = new List<ContainerInfo>();

        if (result.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] {access.Engine} ps failed: " +
                FirstError(result.Stderr, result.Stdout));
            return containers;
        }

        foreach (string line in SplitLines(result.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseContainerLine(line, out var container))
            {
                continue;
            }

            string? upperDirectory = await GetUpperDirectoryAsync(
                access, container.Id, cancellationToken);

            containers.Add(container with { UpperDirectory = upperDirectory });
        }

        return containers;
    }

    /// <summary>
    /// Returns the writable layer of a container when the storage driver
    /// exposes it. It lets the scan and the executor measure the container
    /// itself instead of the whole engine storage.
    /// </summary>
    private static async Task<string?> GetUpperDirectoryAsync(
        ContainerAccess access,
        string id,
        CancellationToken cancellationToken)
    {
        string command =
            $"LC_ALL=C {access.Engine} inspect --format " +
            $"'{{{{.GraphDriver.Data.UpperDir}}}}' {ShellHelper.Quote(id)}";

        var result = await RunAsync(
            command, access.AsRoot, 15_000, cancellationToken);

        if (result.ExitCode != 0)
        {
            return null;
        }

        string path = result.Stdout.Trim();
        if (!Path.IsPathRooted(path))
        {
            return null;
        }

        string root = Path.GetFullPath(access.RootDirectory);
        string fullPath = Path.GetFullPath(path);

        bool underRoot = fullPath.Equals(root, StringComparison.Ordinal) ||
                         fullPath.StartsWith(
                             root + Path.DirectorySeparatorChar,
                             StringComparison.Ordinal);

        return underRoot && Directory.Exists(fullPath) ? fullPath : null;
    }

    /// <summary>Container metadata directory, which differs per engine.</summary>
    public static string GetContainerDirectory(ContainerAccess access, string id)
    {
        string subdirectory = access.Engine == "podman"
            ? "overlay-containers"
            : "containers";

        return Path.Combine(access.RootDirectory, subdirectory, id);
    }

    public static async Task<List<ContainerImage>> ListDanglingImagesAsync(
        ContainerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        string command =
            $"LC_ALL=C {access.Engine} images --no-trunc --filter dangling=true " +
            "--format '{{.ID}}\t{{.Size}}'";

        var result = await RunAsync(
            command, access.AsRoot, 30_000, cancellationToken);
        var images = new List<ContainerImage>();

        if (result.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] {access.Engine} images failed: " +
                FirstError(result.Stderr, result.Stdout));
            return images;
        }

        foreach (string line in SplitLines(result.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryParseImageLine(line, out var image))
            {
                images.Add(image);
            }
        }

        return images;
    }

    public static async Task<ContainerSystemDfEntry?> GetBuildCacheAsync(
        ContainerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        string jsonCommand =
            $"LC_ALL=C {access.Engine} system df --format '{{{{json .}}}}'";
        var json = await RunAsync(
            jsonCommand, access.AsRoot, 60_000, cancellationToken);

        if (json.ExitCode == 0)
        {
            foreach (string line in SplitLines(json.Stdout))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryParseSystemDfLine(line, out var entry) &&
                    entry.Type.Contains("build", StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        // Older engines do not support --format with JSON. Fall back to the
        // regular table so build cache remains visible.
        string tableCommand = $"LC_ALL=C {access.Engine} system df";
        var table = await RunAsync(
            tableCommand, access.AsRoot, 60_000, cancellationToken);

        if (table.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] {access.Engine} system df failed: " +
                FirstError(table.Stderr, table.Stdout));
            return null;
        }

        foreach (string line in SplitLines(table.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryParseSystemDfTableLine(line, out var entry))
            {
                return entry;
            }
        }

        return null;
    }

    public static async Task<List<ContainerVolume>> ListAnonymousUnusedVolumesAsync(
        ContainerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        string command =
            $"LC_ALL=C {access.Engine} volume ls -q -f dangling=true";
        var result = await RunAsync(
            command, access.AsRoot, 30_000, cancellationToken);
        var volumes = new List<ContainerVolume>();

        if (result.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] {access.Engine} volume ls failed: " +
                FirstError(result.Stderr, result.Stdout));
            return volumes;
        }

        foreach (string name in SplitLines(result.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Docker and Podman name anonymous volumes with 64 lowercase hex
            // characters. Named volumes (for example "ollama") may contain
            // data and are never offered.
            if (!IsAnonymousVolume(name))
            {
                continue;
            }

            string inspectCommand =
                $"LC_ALL=C {access.Engine} volume inspect {ShellHelper.Quote(name)} " +
                "--format '{{.Mountpoint}}'";

            var inspect = await RunAsync(
                inspectCommand, access.AsRoot, 15_000, cancellationToken);

            string mountpoint = inspect.Stdout.Trim();
            if (inspect.ExitCode == 0 && Path.IsPathRooted(mountpoint))
            {
                volumes.Add(new ContainerVolume(name, mountpoint));
            }
            else
            {
                progress.Report(
                    $"[WARN] Could not inspect {access.Engine} volume {name}: " +
                    FirstError(inspect.Stderr, inspect.Stdout));
            }
        }

        return volumes;
    }

    internal static bool TryParseContainerLine(string line, out ContainerInfo container)
    {
        container = null!;
        string[] parts = line.Split('\t', 4);
        if (parts.Length < 4)
        {
            return false;
        }

        if (!IsSafeContainerId(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            return false;
        }

        container = new ContainerInfo(
            parts[0].Trim(),
            parts[1].Trim(),
            parts[2].Trim(),
            parts[3].Trim());
        return true;
    }

    internal static bool TryParseImageLine(string line, out ContainerImage image)
    {
        image = null!;
        string[] parts = line.Split('\t', 2);
        if (parts.Length < 2 || !IsSafeContainerId(parts[0]))
        {
            return false;
        }

        image = new ContainerImage(parts[0].Trim(), parts[1].Trim());
        return true;
    }

    internal static bool TryParseSystemDfLine(
        string line,
        out ContainerSystemDfEntry entry)
    {
        entry = null!;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (!TryGetString(root, "Type", out string type))
            {
                return false;
            }

            TryGetString(root, "Reclaimable", out string reclaimable);
            entry = new ContainerSystemDfEntry(
                type, reclaimable, HumanSize.Parse(reclaimable));
            return type.Length > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool TryParseSystemDfTableLine(
        string line,
        out ContainerSystemDfEntry entry)
    {
        entry = null!;
        string text = line.Trim();
        if (!text.Contains("build cache", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = text.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return false;
        }

        // Docker prints "1.0GB (66%)" while Podman may print just "1.0GB".
        // Pick the last token that parses as a size, ignoring percentages.
        for (int index = parts.Length - 1; index >= 0; index--)
        {
            if (HumanSize.TryParse(parts[index], out long bytes))
            {
                entry = new ContainerSystemDfEntry(
                    "Build Cache", parts[index], bytes);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Docker knows the "dead" state, while Podman rejects it and adds
    /// "initialized". Only stopped states are requested in both cases.
    /// </summary>
    internal static string StoppedContainerFilter(string engine) =>
        engine == "podman"
            ? "--filter status=exited --filter status=created --filter status=initialized"
            : "--filter status=exited --filter status=created --filter status=dead";

    /// <summary>Anonymous volume names are 64 lowercase hex characters.</summary>
    internal static bool IsAnonymousVolume(string? name) =>
        name is { Length: 64 } &&
        name.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Accepts sha256 image IDs and full/short container IDs.</summary>
    internal static bool IsSafeContainerId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        const string prefix = "sha256:";
        string id = value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? value[prefix.Length..]
            : value;

        return id.Length is >= 12 and <= 64 &&
               id.All(Uri.IsHexDigit);
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                value = property.Value.GetString() ?? string.Empty;
                return value.Length > 0;
            }
        }

        value = string.Empty;
        return false;
    }

    private static string RootDirectoryCommand(string engine) =>
        engine == "podman"
            ? "LC_ALL=C podman info --format '{{.Store.GraphRoot}}'"
            : "LC_ALL=C docker info --format '{{.DockerRootDir}}'";

    private static string DefaultRootDirectory(string engine, bool asRoot)
    {
        if (engine == "podman")
        {
            return asRoot
                ? "/var/lib/containers/storage"
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local", "share", "containers", "storage");
        }

        return "/var/lib/docker";
    }

    private static string DisplayName(string engine) =>
        engine == "podman" ? "Podman" : "Docker";

    private static bool IsUnderHome(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.Equals(home, StringComparison.Ordinal) ||
               path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        string command,
        bool asRoot,
        int timeoutMs,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => asRoot
                ? ShellHelper.EjecutarComoRoot(command, timeoutMs)
                : ShellHelper.Ejecutar(command, timeoutMs),
            cancellationToken);

    private static IEnumerable<string> SplitLines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0);

    private static string FirstError(string stderr, string stdout)
    {
        string detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return detail.Trim();
    }
}
