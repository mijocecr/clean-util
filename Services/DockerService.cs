using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;

namespace CLEAN_Util.Services;

/// <summary>Whether Docker is usable and which privilege mode to use.</summary>
public sealed record DockerAccess(
    bool Available,
    bool AsRoot,
    string RootDirectory,
    string Message);

public sealed record DockerContainer(
    string Id,
    string Name,
    string Status,
    string Image);

public sealed record DockerImage(string Id, string SizeText);

public sealed record DockerVolume(string Name, string Mountpoint);

public sealed record DockerSystemDfEntry(
    string Type,
    string ReclaimableText,
    long ReclaimableBytes);

/// <summary>
/// Read-only Docker discovery. It only reports objects Docker itself considers
/// unused: stopped containers, dangling images, anonymous unused volumes and
/// build cache. Running containers, tagged images and named volumes are never
/// offered.
/// </summary>
public static class DockerService
{
    private const string InfoVersionCommand =
        "LC_ALL=C docker info --format '{{.ServerVersion}}'";

    private const string InfoRootCommand =
        "LC_ALL=C docker info --format '{{.DockerRootDir}}'";

    public static async Task<DockerAccess> DetectAsync(
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!CommandLocator.Exists("docker"))
        {
            return new DockerAccess(false, false, string.Empty, "the docker CLI is not installed.");
        }

        var userInfo = await RunAsync(
            InfoVersionCommand, asRoot: false, 15_000, cancellationToken);

        bool userWorks = userInfo.ExitCode == 0 &&
                         !string.IsNullOrWhiteSpace(userInfo.Stdout);
        bool asRoot = false;

        if (!userWorks)
        {
            if (!canUseRoot)
            {
                return new DockerAccess(
                    false,
                    false,
                    string.Empty,
                    "the Docker daemon is not accessible and sudo is unavailable.");
            }

            var rootInfo = await RunAsync(
                InfoVersionCommand, asRoot: true, 15_000, cancellationToken);

            if (rootInfo.ExitCode != 0 || string.IsNullOrWhiteSpace(rootInfo.Stdout))
            {
                return new DockerAccess(
                    false,
                    false,
                    string.Empty,
                    FirstError(rootInfo.Stderr, rootInfo.Stdout));
            }

            asRoot = true;
        }

        var rootDirectory = await RunAsync(
            InfoRootCommand, asRoot, 15_000, cancellationToken);

        string dockerRoot = rootDirectory.ExitCode == 0
            ? rootDirectory.Stdout.Trim()
            : "/var/lib/docker";

        if (!Path.IsPathRooted(dockerRoot))
        {
            dockerRoot = "/var/lib/docker";
        }

        // Rootful Docker keeps its data in a root-owned directory. If sudo is
        // not available, measuring and cleaning it safely is not possible.
        if (userWorks && !canUseRoot && !IsUnderHome(dockerRoot))
        {
            return new DockerAccess(
                false,
                false,
                dockerRoot,
                "rootful Docker requires sudo for a safe, measurable cleanup.");
        }

        // Rootful Docker keeps its data in a root-owned directory. If sudo is
        // available, use it for both commands and measurements so the freed
        // bytes can be measured accurately. Rootless Docker stays user-owned.
        if (userWorks && canUseRoot && !IsUnderHome(dockerRoot))
        {
            var rootCheck = await RunAsync(
                InfoVersionCommand, asRoot: true, 15_000, cancellationToken);

            if (rootCheck.ExitCode == 0)
            {
                asRoot = true;
            }
            else
            {
                progress.Report(
                    "[WARN] Docker is not available through sudo; skipping it to keep the cleanup measurable.");
                return new DockerAccess(
                    false,
                    false,
                    dockerRoot,
                    "rootful Docker is not available through sudo.");
            }
        }

        string mode = asRoot ? "as root" : "as the current user";
        progress.Report($"[INFO] Docker available {mode} (data: {dockerRoot}).");

        return new DockerAccess(true, asRoot, dockerRoot, "Docker is available.");
    }

    public static async Task<List<DockerContainer>> ListStoppedContainersAsync(
        DockerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        const string command =
            "LC_ALL=C docker ps -a --no-trunc " +
            "--filter status=exited --filter status=created --filter status=dead " +
            "--format '{{.ID}}\t{{.Names}}\t{{.Status}}\t{{.Image}}'";

        var result = await RunAsync(command, access.AsRoot, 30_000, cancellationToken);
        var containers = new List<DockerContainer>();

        if (result.ExitCode != 0)
        {
            progress.Report($"[WARN] docker ps failed: {FirstError(result.Stderr, result.Stdout)}");
            return containers;
        }

        foreach (string line in SplitLines(result.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryParseContainerLine(line, out var container))
            {
                containers.Add(container);
            }
        }

        return containers;
    }

    public static async Task<List<DockerImage>> ListDanglingImagesAsync(
        DockerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        const string command =
            "LC_ALL=C docker images --no-trunc --filter dangling=true " +
            "--format '{{.ID}}\t{{.Size}}'";

        var result = await RunAsync(command, access.AsRoot, 30_000, cancellationToken);
        var images = new List<DockerImage>();

        if (result.ExitCode != 0)
        {
            progress.Report($"[WARN] docker images failed: {FirstError(result.Stderr, result.Stdout)}");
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

    public static async Task<DockerSystemDfEntry?> GetBuildCacheAsync(
        DockerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        const string jsonCommand = "LC_ALL=C docker system df --format '{{json .}}'";
        var json = await RunAsync(jsonCommand, access.AsRoot, 60_000, cancellationToken);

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

        // Older Docker versions do not support --format with JSON. Fall back
        // to the regular table so build cache remains visible.
        var table = await RunAsync(
            "LC_ALL=C docker system df", access.AsRoot, 60_000, cancellationToken);

        if (table.ExitCode != 0)
        {
            progress.Report($"[WARN] docker system df failed: {FirstError(table.Stderr, table.Stdout)}");
            return null;
        }

        foreach (string line in SplitLines(table.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryParseSystemDfTableLine(line, out var entry) &&
                entry.Type.Contains("build", StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    public static async Task<List<DockerVolume>> ListAnonymousUnusedVolumesAsync(
        DockerAccess access,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        const string command = "LC_ALL=C docker volume ls -q -f dangling=true";
        var result = await RunAsync(command, access.AsRoot, 30_000, cancellationToken);
        var volumes = new List<DockerVolume>();

        if (result.ExitCode != 0)
        {
            progress.Report($"[WARN] docker volume ls failed: {FirstError(result.Stderr, result.Stdout)}");
            return volumes;
        }

        foreach (string name in SplitLines(result.Stdout))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // `docker volume prune` without -a only removes anonymous volumes:
            // 64 lowercase hex characters. Named volumes (for example "ollama")
            // may contain data and are never offered.
            if (!IsAnonymousVolume(name))
            {
                continue;
            }

            string inspectCommand =
                "LC_ALL=C docker volume inspect " + ShellHelper.Quote(name) +
                " --format '{{.Mountpoint}}'";

            var inspect = await RunAsync(
                inspectCommand, access.AsRoot, 15_000, cancellationToken);

            string mountpoint = inspect.Stdout.Trim();
            if (inspect.ExitCode == 0 && Path.IsPathRooted(mountpoint))
            {
                volumes.Add(new DockerVolume(name, mountpoint));
            }
            else
            {
                progress.Report(
                    $"[WARN] Could not inspect Docker volume {name}: " +
                    FirstError(inspect.Stderr, inspect.Stdout));
            }
        }

        return volumes;
    }

    internal static bool TryParseContainerLine(string line, out DockerContainer container)
    {
        container = null!;
        string[] parts = line.Split('\t', 4);
        if (parts.Length < 4)
        {
            return false;
        }

        if (!IsSafeDockerId(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            return false;
        }

        container = new DockerContainer(
            parts[0].Trim(),
            parts[1].Trim(),
            parts[2].Trim(),
            parts[3].Trim());
        return true;
    }

    internal static bool TryParseImageLine(string line, out DockerImage image)
    {
        image = null!;
        string[] parts = line.Split('\t', 2);
        if (parts.Length < 2 || !IsSafeDockerId(parts[0]))
        {
            return false;
        }

        image = new DockerImage(parts[0].Trim(), parts[1].Trim());
        return true;
    }

    internal static bool TryParseSystemDfLine(string line, out DockerSystemDfEntry entry)
    {
        entry = null!;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (!root.TryGetProperty("Type", out var typeElement))
            {
                return false;
            }

            string type = typeElement.GetString() ?? string.Empty;
            string reclaimable = root.TryGetProperty("Reclaimable", out var reclaimableElement)
                ? reclaimableElement.GetString() ?? string.Empty
                : string.Empty;

            entry = new DockerSystemDfEntry(
                type, reclaimable, HumanSize.Parse(reclaimable));
            return type.Length > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool TryParseSystemDfTableLine(string line, out DockerSystemDfEntry entry)
    {
        entry = null!;
        string text = line.Trim();
        if (!text.StartsWith("Build Cache", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = text.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length < 6)
        {
            return false;
        }

        string reclaimable = parts[5];
        entry = new DockerSystemDfEntry(
            "Build Cache", reclaimable, HumanSize.Parse(reclaimable));
        return true;
    }

    /// <summary>Docker anonymous volume names are 64 lowercase hex characters.</summary>
    internal static bool IsAnonymousVolume(string? name) =>
        name is { Length: 64 } &&
        name.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Accepts sha256 image IDs and full/short container IDs.</summary>
    internal static bool IsSafeDockerId(string? value)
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
