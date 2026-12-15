using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Reads and writes the per-user settings file. Loading never throws: an
/// invalid, unreadable or world-readable file is ignored with a warning and the
/// caller keeps working with defaults. Saving is atomic and writes the file with
/// mode 0600 on Linux.
/// </summary>
public static class SettingsStore
{
    public const string DirectoryName = "clean-util";
    public const string FileName = "settings.json";

    private const UnixFileMode InsecureBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>Default settings path, honoring XDG_CONFIG_HOME.</summary>
    public static string DefaultPath
    {
        get
        {
            string? configured = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            string configHome = !string.IsNullOrWhiteSpace(configured) &&
                                Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".config");

            return Path.Combine(configHome, DirectoryName, FileName);
        }
    }

    public static CleanUtilSettings Load(string? path = null, Action<string>? warning = null)
    {
        path ??= DefaultPath;

        try
        {
            if (!File.Exists(path))
            {
                return new CleanUtilSettings();
            }

            if (HasInsecurePermissions(path))
            {
                warning?.Invoke(
                    $"Ignoring settings with insecure permissions (expected 0600): {path}");
                return new CleanUtilSettings();
            }

            string json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<CleanUtilSettings>(json, JsonOptions);

            if (settings is null)
            {
                warning?.Invoke($"Ignoring empty settings file: {path}");
                return new CleanUtilSettings();
            }

            if (settings.Version != CleanUtilSettings.CurrentVersion)
            {
                warning?.Invoke(
                    $"Ignoring settings with unsupported version " +
                    $"{settings.Version}: {path}");
                return new CleanUtilSettings();
            }

            return Normalize(settings);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException or
            NotSupportedException or ArgumentException)
        {
            warning?.Invoke($"Could not read settings ({ex.Message}); using defaults.");
            return new CleanUtilSettings();
        }
    }

    /// <summary>Serializes settings with the same schema used on disk.</summary>
    public static string ToJson(CleanUtilSettings settings) =>
        JsonSerializer.Serialize(
            settings with { Version = CleanUtilSettings.CurrentVersion },
            JsonOptions);

    public static void Save(CleanUtilSettings settings, string? path = null)
    {
        path ??= DefaultPath;

        string directory = Path.GetDirectoryName(path)
            ?? throw new ArgumentException("The settings path has no directory.", nameof(path));
        Directory.CreateDirectory(directory);

        string json = ToJson(settings);

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            File.WriteAllText(temporary, json);

            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(
                    temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>True when the item matches a persistent ID or category exclusion.</summary>
    public static bool IsExcluded(CleanUtilSettings settings, ScanItem item) =>
        settings.ExcludedIds.Any(pattern => CliOptions.IdMatches(item.Id, pattern)) ||
        settings.ExcludedCategories.Any(category =>
            item.Category.Contains(category, StringComparison.OrdinalIgnoreCase));

    private static CleanUtilSettings Normalize(CleanUtilSettings settings) => settings with
    {
        ExcludedIds = NormalizeList(settings.ExcludedIds),
        ExcludedCategories = NormalizeList(settings.ExcludedCategories),
        LargeFileThresholdBytes = settings.LargeFileThresholdBytes > 0
            ? settings.LargeFileThresholdBytes
            : new CleanUtilSettings().LargeFileThresholdBytes
    };

    private static string[] NormalizeList(IEnumerable<string>? values) =>
        (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool HasInsecurePermissions(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            return (mode & InsecureBits) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the original save error is more useful.
        }
    }
}
