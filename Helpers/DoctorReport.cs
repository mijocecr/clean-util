using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;
using CLEAN_Util.Services;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Read-only diagnostics for support and bug reports. It never runs cleanup
/// actions, never asks for a password, and never measures cache sizes with du.
/// </summary>
public static class DoctorReport
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly string[] RelevantTools =
    [
        "sudo", "pkexec", "btrfs", "snapper", "findmnt", "du", "stat",
        "docker", "podman", "flatpak", "snap", "paccache", "git"
    ];

    public static async Task<DoctorSnapshot> CollectAsync(
        SystemProfile? profile = null,
        CancellationToken cancellationToken = default)
    {
        profile ??= await OsDetector.GetProfileAsync();
        var sudoProbe = SudoEnvironment.Inspect();
        var sudoStatus = new { CanUseSudo = SudoEnvironment.HasSudoAccess(sudoProbe), Reason = SudoReason(sudoProbe) };
        var disk = DiskUsageProbe.Read();
        var rootMount = MountInfoProbe.Read();
        string kernel = ReadKernelRelease();

        var tools = new List<DoctorTool>();
        foreach (var tool in RelevantTools.Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? path = FindOnPath(tool);
            tools.Add(new DoctorTool(
                Name: tool,
                Available: path is not null,
                Path: path,
                Version: path is null ? null : await ReadVersionAsync(tool, cancellationToken)));
        }

        // Also report detected package manager tool.
        if (!string.IsNullOrWhiteSpace(profile.PackageManager) &&
            tools.All(t => !string.Equals(t.Name, profile.PackageManager, StringComparison.Ordinal)))
        {
            string? path = FindOnPath(profile.PackageManager);
            tools.Insert(0, new DoctorTool(
                Name: profile.PackageManager,
                Available: path is not null,
                Path: path,
                Version: path is null ? null : await ReadVersionAsync(profile.PackageManager, cancellationToken)));
        }

        var lockDef = PackageManagerCatalog.GetLockDefinition(profile.PackageManager);
        DoctorLockStatus? lockStatus = null;
        if (lockDef is not null)
        {
            var status = await PackageManagerLock.CheckAsync(profile.PackageManager, cancellationToken);
            lockStatus = new DoctorLockStatus(
                Manager: status.Manager,
                State: status.State.ToString(),
                IsBusy: status.IsBusy,
                Reason: status.Reason ?? string.Empty);
        }

        var cachePaths = BuildCachePaths(profile);
        var scopes = await BuildScopesAsync(profile, cancellationToken);
        var permissions = BuildPermissionChecks();

        return new DoctorSnapshot(
            SchemaVersion: SchemaVersion,
            GeneratedAtUtc: DateTimeOffset.UtcNow.ToString("o"),
            Version: GetVersion(),
            Runtime: RuntimeInformation.FrameworkDescription,
            OsDescription: RuntimeInformation.OSDescription,
            Kernel: kernel,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            User: Environment.UserName,
            IsRoot: string.Equals(Environment.UserName, "root", StringComparison.Ordinal) ||
                    (Environment.GetEnvironmentVariable("EUID") == "0"),
            Groups: sudoProbe.Groups,
            CanUseSudo: sudoStatus.CanUseSudo,
            SudoBinaryPresent: sudoProbe.SudoBinaryPresent,
            SudoReason: sudoStatus.Reason,
            Profile: new DoctorProfile(
                DistroId: profile.DistroId,
                DistroName: profile.DistroName,
                PrettyName: profile.PrettyName,
                VersionId: profile.VersionId,
                PackageManager: profile.PackageManager,
                PackageManagerLabel: PackageManagerCatalog.GetDisplayName(profile.PackageManager),
                RootFilesystem: rootMount.IsAvailable ? rootMount.FileSystem : (profile.RootFilesystem ?? string.Empty),
                RootDevice: rootMount.IsAvailable ? rootMount.Source : (profile.RootDevice ?? string.Empty),
                RootMountPoint: rootMount.MountPoint,
                RootMountOptions: rootMount.IsAvailable ? rootMount.Options : (profile.RootMountOptions ?? string.Empty)),
            Disk: new DoctorDisk(
                MountPoint: DiskUsageProbe.SystemMountPoint,
                Available: disk.IsAvailable,
                TotalBytes: disk.TotalBytes,
                FreeBytes: disk.FreeBytes),
            PackageManagerLock: lockStatus,
            Tools: tools,
            CachePaths: cachePaths,
            Scopes: scopes,
            Permissions: permissions,
            Notes: BuildNotes(profile, lockStatus, scopes));
    }

    private static List<DoctorCachePath> BuildCachePaths(SystemProfile profile)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string cacheHome = GetXdgDirectory("XDG_CACHE_HOME", Path.Combine(home, ".cache"));
        string dataHome = GetXdgDirectory("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
        string cargoHome = GetXdgDirectory("CARGO_HOME", Path.Combine(home, ".cargo"));
        string nugetHome = GetXdgDirectory("NUGET_PACKAGES", Path.Combine(home, ".nuget", "packages"));

        var paths = new List<(string Label, string Path, bool RequiresRoot)>();
        var pkg = PackageManagerCatalog.GetCacheDefinition(profile.PackageManager, CommandLocator.Exists("paccache"));
        if (pkg is not null)
        {
            foreach (var path in pkg.CachePaths)
                paths.Add(($"{pkg.DisplayName} cache", path, true));
        }

        paths.Add(("User cache", cacheHome, false));
        paths.Add(("User data", dataHome, false));
        paths.Add(("Thumbnails", Path.Combine(cacheHome, "thumbnails"), false));
        paths.Add(("Trash", Path.Combine(dataHome, "Trash"), false));
        paths.Add(("pip cache", Path.Combine(cacheHome, "pip"), false));
        paths.Add(("npm cache", Path.Combine(cacheHome, "npm"), false));
        paths.Add(("pnpm store", Path.Combine(dataHome, "pnpm", "store"), false));
        paths.Add(("yarn cache", Path.Combine(cacheHome, "yarn"), false));
        paths.Add(("Cargo registry cache", Path.Combine(cargoHome, "registry"), false));
        paths.Add(("Cargo git cache", Path.Combine(cargoHome, "git"), false));
        paths.Add(("NuGet packages", nugetHome, false));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<DoctorCachePath>();
        foreach (var (label, path, requiresRoot) in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !seen.Add(path))
                continue;
            bool exists = Directory.Exists(path) || File.Exists(path);
            result.Add(new DoctorCachePath(label, path, exists, requiresRoot));
        }
        return result;
    }

    private static async Task<List<DoctorScopeStatus>> BuildScopesAsync(
        SystemProfile profile,
        CancellationToken cancellationToken)
    {
        var scopes = new List<DoctorScopeStatus>();

        // Snap
        if (CommandLocator.Exists("snap"))
        {
            try
            {
                var (ok, detail) = await ProbeSnapAsync(cancellationToken);
                scopes.Add(new DoctorScopeStatus("snap", true, ok ? "available" : "unavailable", ok ? null : detail, ok ? detail : null));
            }
            catch (Exception ex)
            {
                scopes.Add(new DoctorScopeStatus("snap", true, "error", ex.Message, null));
            }
        }
        else
        {
            scopes.Add(new DoctorScopeStatus("snap", false, "not installed", null, null));
        }

        // Flatpak
        if (CommandLocator.Exists("flatpak"))
        {
            try
            {
                var installs = new List<string>();
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (Directory.Exists("/var/lib/flatpak")) installs.Add("system");
                if (Directory.Exists(Path.Combine(home, ".local", "share", "flatpak"))) installs.Add("user");
                scopes.Add(new DoctorScopeStatus("flatpak", true, "available", null,
                    installs.Count == 0 ? "no installations detected" : string.Join(", ", installs)));
            }
            catch (Exception ex)
            {
                scopes.Add(new DoctorScopeStatus("flatpak", true, "error", ex.Message, null));
            }
        }
        else
        {
            scopes.Add(new DoctorScopeStatus("flatpak", false, "not installed", null, null));
        }

        // Docker / Podman
        foreach (var engine in new[] { "docker", "podman" })
        {
            if (!CommandLocator.Exists(engine))
            {
                scopes.Add(new DoctorScopeStatus(engine, false, "not installed", null, null));
                continue;
            }

            try
            {
                var access = await ContainerEngineService.DetectAsync(engine, canUseRoot: false, new Progress<string>(_ => { }), cancellationToken);
                scopes.Add(new DoctorScopeStatus(
                    engine,
                    true,
                    access.Available ? "available" : "unavailable",
                    access.Available ? null : access.Message,
                    access.Available ? $"rootless/root dir: {access.RootDirectory}" : null));
            }
            catch (Exception ex)
            {
                scopes.Add(new DoctorScopeStatus(engine, true, "error", ex.Message, null));
            }
        }

        // Btrfs / Snapper
        bool hasBtrfs = string.Equals(profile.RootFilesystem, "btrfs", StringComparison.OrdinalIgnoreCase)
                        || rootHasBtrfs();
        scopes.Add(new DoctorScopeStatus("btrfs-root", hasBtrfs, hasBtrfs ? "detected" : "not detected", null,
            hasBtrfs ? $"root filesystem: {profile.RootFilesystem ?? "btrfs"}" : null));
        scopes.Add(new DoctorScopeStatus("snapper", CommandLocator.Exists("snapper"),
            CommandLocator.Exists("snapper") ? "installed" : "not installed", null, null));

        if (hasBtrfs)
        {
            try
            {
                var mounts = await DetectBtrfsMountPointsAsync(cancellationToken);
                bool? quotas = await ProbeBtrfsQuotasAsync(mounts, cancellationToken);
                string quotaText = quotas is null ? "unknown (needs admin)" : quotas.Value ? "enabled" : "disabled";
                scopes.Add(new DoctorScopeStatus("btrfs-quotas", true, quotaText, null,
                    mounts.Count == 0 ? "no Btrfs mounts detected" : string.Join(", ", mounts)));
            }
            catch (Exception ex)
            {
                scopes.Add(new DoctorScopeStatus("btrfs-quotas", true, "error", ex.Message, null));
            }
        }

        return scopes;
    }

    private static bool rootHasBtrfs()
    {
        try { return new DriveInfo("/").IsReady; } catch { return false; }
    }

    private static string SudoReason(SudoEnvironment.Probe probe)
    {
        if (probe.IsRoot) return "Running as root.";
        if (!probe.SudoBinaryPresent) return "sudo binary not found.";
        if (SudoEnvironment.IsInSudoGroup(probe.Groups)) return "User is in a sudo-capable group.";
        if (probe.NonInteractiveExitCode == 0) return "sudo -n -l succeeded (NOPASSWD).";
        if (probe.NonInteractiveOutput.Contains("password is required", StringComparison.OrdinalIgnoreCase))
            return "User is a sudoer (password required).";
        return "User cannot use sudo.";
    }

    private static async Task<(bool Ok, string Detail)> ProbeSnapAsync(CancellationToken cancellationToken)
    {
        // Read-only, no sudo. `snap list --all` is normally readable by users.
        var result = await ProcessRunner.RunAsync(
            "snap",
            new[] { "list", "--all" },
            TimeSpan.FromSeconds(5),
            cancellationToken);
        if (result.TimedOut)
            return (false, "timed out");
        if (result.ExitCode != 0)
        {
            string err = (result.Stderr.Length > 0 ? result.Stderr : result.Stdout).Trim();
            return (false, err.Length > 120 ? err[..120] + "..." : err);
        }

        int disabled = 0;
        foreach (var line in result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Contains("disabled", StringComparison.OrdinalIgnoreCase))
                disabled++;
        }
        return (true, $"{disabled} disabled revision line(s) detected");
    }

    private static async Task<bool?> ProbeBtrfsQuotasAsync(List<string> mounts, CancellationToken cancellationToken)
    {
        if (mounts.Count == 0) return null;
        // `btrfs quota status` needs admin on most systems. Do NOT use sudo.
        // Try non-root first; if it fails, return unknown.
        foreach (var mount in mounts)
        {
            try
            {
                var result = await ProcessRunner.RunAsync(
                    "btrfs",
                    new[] { "quota", "status", mount },
                    TimeSpan.FromSeconds(3),
                    cancellationToken);
                if (result.ExitCode != 0)
                    return null; // likely needs admin; don't guess
                // parse
                var output = result.Stdout;
                foreach (string line in output.Split('\n'))
                {
                    int index = line.IndexOf("Enabled:", StringComparison.OrdinalIgnoreCase);
                    if (index < 0) continue;
                    string value = line[(index + "Enabled:".Length)..].Trim();
                    return value.StartsWith("yes", StringComparison.OrdinalIgnoreCase);
                }
                return null;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static async Task<List<string>> DetectBtrfsMountPointsAsync(CancellationToken cancellationToken)
    {
        // Read-only: parse /proc/self/mounts for btrfs mount points.
        var mounts = new List<string>();
        try
        {
            string mountsText = await File.ReadAllTextAsync("/proc/self/mounts", cancellationToken);
            foreach (var line in mountsText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                if (!string.Equals(parts[2], "btrfs", StringComparison.OrdinalIgnoreCase)) continue;
                string mountPoint = parts[1].Replace("\\040", " ");
                if (!mounts.Contains(mountPoint, StringComparer.Ordinal))
                    mounts.Add(mountPoint);
            }
        }
        catch
        {
            // best-effort
        }
        return mounts;
    }

    private static List<DoctorPermissionCheck> BuildPermissionChecks()
    {
        var checks = new List<(string Label, string Path)>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string configHome = GetXdgDirectory("XDG_CONFIG_HOME", Path.Combine(home, ".config"));
        checks.Add(("User config", configHome));
        checks.Add(("CLEAN-Util config dir", Path.Combine(configHome, "clean-util")));
        checks.Add(("CLEAN-Util settings", Path.Combine(configHome, "clean-util", "settings.json")));
        checks.Add(("CLEAN-Util log dir", Path.Combine(configHome, "clean-util")));
        checks.Add(("/var/cache", "/var/cache"));
        checks.Add(("/var/tmp", "/var/tmp"));
        checks.Add(("/tmp", "/tmp"));

        var result = new List<DoctorPermissionCheck>();
        foreach (var (label, path) in checks)
        {
            try
            {
                bool exists = Path.Exists(path);
                string? mode = null;
                if (exists && !OperatingSystem.IsWindows())
                {
                    var modeValue = File.GetUnixFileMode(path);
                    mode = Convert.ToString((int)modeValue, 8).PadLeft(4, '0');
                }
                result.Add(new DoctorPermissionCheck(label, path, exists, mode));
            }
            catch (Exception ex)
            {
                result.Add(new DoctorPermissionCheck(label, path, false, null, ex.Message));
            }
        }
        return result;
    }

    private static List<string> BuildNotes(SystemProfile profile, DoctorLockStatus? lockStatus, List<DoctorScopeStatus> scopes)
    {
        var notes = new List<string>();
        if (string.IsNullOrWhiteSpace(profile.PackageManager))
            notes.Add("No supported package manager was detected on PATH.");
        if (lockStatus?.IsBusy == true)
            notes.Add($"Package manager is busy: {lockStatus.Reason}");
        if (scopes.Any(s => s.Name == "docker" && s.Status == "unavailable"))
            notes.Add("Docker is installed but not currently accessible in user scope.");
        if (scopes.Any(s => s.Name == "podman" && s.Status == "unavailable"))
            notes.Add("Podman is installed but not currently accessible in user scope.");
        notes.Add("No cleanup actions were executed. Cache sizes were not measured.");
        return notes;
    }

    private static async Task<string?> ReadVersionAsync(string tool, CancellationToken cancellationToken)
    {
        foreach (var arg in new[] { "--version", "-V", "version" })
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(2));
                var psi = new ProcessStartInfo
                {
                    FileName = tool,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(arg);
                using var proc = Process.Start(psi);
                if (proc is null) continue;
                var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
                await proc.WaitForExitAsync(cts.Token);
                string text = (await stdoutTask) + "\n" + (await stderrTask);
                var line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(line))
                    return TrimVersion(line);
                // some tools print version to stderr or exit nonzero but still useful
                if (!string.IsNullOrWhiteSpace(line) && line.Length < 160)
                    return TrimVersion(line);
            }
            catch
            {
                // ignore; best-effort.
            }
        }
        return null;
    }

    private static string TrimVersion(string line)
    {
        line = line.Trim();
        return line.Length <= 120 ? line : line[..120] + "...";
    }

    private static string ReadKernelRelease()
    {
        try
        {
            if (File.Exists("/proc/sys/kernel/osrelease"))
                return File.ReadAllText("/proc/sys/kernel/osrelease").Trim();
        }
        catch { }
        return Environment.OSVersion.VersionString;
    }

    private static string? FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir, executable);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static string GetVersion() =>
        typeof(DoctorReport).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? typeof(DoctorReport).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    private static string GetXdgDirectory(string variable, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value))
            return fallback;
        return value;
    }

    public static string ToJson(DoctorSnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot, JsonOptions);

    public static string ToText(DoctorSnapshot snapshot)
    {
        var lines = new List<string>
        {
            $"CLEAN-Util doctor (schema {snapshot.SchemaVersion})",
            $"Generated: {snapshot.GeneratedAtUtc}",
            $"Version: {snapshot.Version}",
            $"Runtime: {snapshot.Runtime}",
            $"OS: {snapshot.OsDescription} ({snapshot.Architecture})",
            $"Kernel: {snapshot.Kernel}",
            "",
            "System",
            $"  Distro: {snapshot.Profile.PrettyName} [{snapshot.Profile.DistroId} {snapshot.Profile.VersionId}]",
            $"  Package manager: {snapshot.Profile.PackageManagerLabel} ({snapshot.Profile.PackageManager})",
            $"  Root FS: {snapshot.Profile.RootFilesystem}  device={snapshot.Profile.RootDevice}  options={snapshot.Profile.RootMountOptions}",
            $"  Disk: {(snapshot.Disk.Available ? $"{ByteFormatter.Format(snapshot.Disk.FreeBytes)} free / {ByteFormatter.Format(snapshot.Disk.TotalBytes)} total" : "unavailable")}",
            "",
            "User / privileges",
            $"  User: {snapshot.User} (root={snapshot.IsRoot})",
            $"  Groups: {string.Join(", ", snapshot.Groups)}",
            $"  sudo binary: {(snapshot.SudoBinaryPresent ? "yes" : "no")}",
            $"  Can use sudo now: {(snapshot.CanUseSudo ? "yes" : "no")}",
            $"  Reason: {snapshot.SudoReason}",
            "",
            "Package manager lock",
        };

        if (snapshot.PackageManagerLock is null)
            lines.Add("  (no lock definition for detected manager)");
        else
        {
            lines.Add($"  Manager: {snapshot.PackageManagerLock.Manager}");
            lines.Add($"  State: {snapshot.PackageManagerLock.State} (busy={snapshot.PackageManagerLock.IsBusy})");
            lines.Add($"  Reason: {snapshot.PackageManagerLock.Reason}");
        }

        lines.Add("");
        lines.Add("Tools");
        foreach (var t in snapshot.Tools)
            lines.Add($"  {(t.Available ? "[x]" : "[ ]")} {t.Name,-12} {(t.Available ? t.Path : "not found")}{(t.Version is null ? "" : "  |  " + t.Version)}");

        lines.Add("");
        lines.Add("Cache/config paths");
        foreach (var p in snapshot.CachePaths)
            lines.Add($"  {(p.Exists ? "[x]" : "[ ]")} {p.Label}: {p.Path}{(p.RequiresRoot ? " (root)" : "")}");

        lines.Add("");
        lines.Add("Scopes");
        foreach (var s in snapshot.Scopes)
            lines.Add($"  - {s.Name}: {s.Status}{(s.Detail is null ? "" : "  |  " + s.Detail)}{(s.Error is null ? "" : "  |  error: " + s.Error)}");

        lines.Add("");
        lines.Add("Permissions / paths");
        foreach (var p in snapshot.Permissions)
            lines.Add($"  {(p.Exists ? "[x]" : "[ ]")} {p.Label}: {p.Path}{(p.Mode is null ? "" : "  mode=" + p.Mode)}{(p.Error is null ? "" : "  error: " + p.Error)}");

        if (snapshot.Notes.Count > 0)
        {
            lines.Add("");
            lines.Add("Notes");
            foreach (var n in snapshot.Notes) lines.Add($"  - {n}");
        }

        return string.Join(Environment.NewLine, lines);
    }
}

public sealed record DoctorSnapshot(
    int SchemaVersion,
    string GeneratedAtUtc,
    string Version,
    string Runtime,
    string OsDescription,
    string Kernel,
    string Architecture,
    string User,
    bool IsRoot,
    IReadOnlyList<string> Groups,
    bool CanUseSudo,
    bool SudoBinaryPresent,
    string SudoReason,
    DoctorProfile Profile,
    DoctorDisk Disk,
    DoctorLockStatus? PackageManagerLock,
    IReadOnlyList<DoctorTool> Tools,
    IReadOnlyList<DoctorCachePath> CachePaths,
    IReadOnlyList<DoctorScopeStatus> Scopes,
    IReadOnlyList<DoctorPermissionCheck> Permissions,
    IReadOnlyList<string> Notes);

public sealed record DoctorProfile(
    string DistroId,
    string DistroName,
    string PrettyName,
    string VersionId,
    string PackageManager,
    string PackageManagerLabel,
    string RootFilesystem,
    string RootDevice,
    string RootMountPoint,
    string RootMountOptions);

public sealed record DoctorDisk(string MountPoint, bool Available, long TotalBytes, long FreeBytes);
public sealed record DoctorLockStatus(string Manager, string State, bool IsBusy, string Reason);
public sealed record DoctorTool(string Name, bool Available, string? Path, string? Version);
public sealed record DoctorCachePath(string Label, string Path, bool Exists, bool RequiresRoot);
public sealed record DoctorScopeStatus(string Name, bool Installed, string Status, string? Error, string? Detail);
public sealed record DoctorPermissionCheck(string Label, string Path, bool Exists, string? Mode, string? Error = null);
