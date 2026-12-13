using CLEAN_Util.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Read-only host detection: distribution, package manager and root
/// filesystem. Never requires root and never modifies the system.
/// </summary>
public static class OsDetector
{
    public static async Task<SystemProfile> GetProfileAsync()
    {
        var osRelease = ReadOsRelease();
        var rootMount = await DetectRootMountAsync();
        var rootFilesystem = rootMount.IsAvailable ? rootMount.FileSystem : null;

        return new SystemProfile
        {
            DistroId = osRelease.GetValueOrDefault("ID", "unknown"),
            DistroName = osRelease.GetValueOrDefault("NAME", "Linux"),
            PrettyName = osRelease.GetValueOrDefault("PRETTY_NAME", "Unknown distribution"),
            VersionId = osRelease.GetValueOrDefault("VERSION_ID", string.Empty),
            PackageManager = DetectPackageManager(),
            RootFilesystem = rootFilesystem,
            RootDevice = rootMount.IsAvailable ? rootMount.Source : null,
            RootSubvolume = rootMount.Subvolume,
            RootMountOptions = rootMount.Options,
            FilesystemSummary = rootFilesystem ?? "--"
        };
    }

    private static Dictionary<string, string> ReadOsRelease()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var line in File.ReadLines("/etc/os-release"))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                var separator = trimmed.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                var key = trimmed[..separator];
                var value = trimmed[(separator + 1)..].Trim('"', '\'');
                values[key] = value;
            }
        }
        catch (IOException)
        {
            // /etc/os-release is absent or unreadable: keep the defaults.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above: detection is best-effort.
        }

        return values;
    }

    private static string DetectPackageManager()
    {
        foreach (var manager in PackageManagerCatalog.DetectionOrder)
        {
            if (IsOnPath(manager))
            {
                return manager;
            }
        }

        return string.Empty;
    }

    private static bool IsOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(directory, executable)))
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry: ignore it.
            }
        }

        return false;
    }

    private static async Task<RootMountInfo> DetectRootMountAsync()
    {
        var mount = MountInfoProbe.Read();
        if (mount.IsAvailable)
        {
            return mount;
        }

        try
        {
            var output = await RunAsync(
                "findmnt", ["-n", "-r", "-o", "SOURCE,FSTYPE,OPTIONS", "/"]);
            return MountInfoProbe.ParseFindmnt(output) ?? RootMountInfo.Unavailable;
        }
        catch (Exception)
        {
            return RootMountInfo.Unavailable;
        }
    }

    /// <summary>
    /// Runs an external command without a shell and returns its stdout.
    /// Arguments are passed one by one to avoid shell injection.
    /// </summary>
    internal static async Task<string> RunAsync(string fileName, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start '{fileName}'.");

        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return stdout;
    }
}
