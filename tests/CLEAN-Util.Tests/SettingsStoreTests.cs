using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly List<string> _temporaryDirectories = [];

    [Fact]
    public void MissingFileReturnsDefaultsWithoutWarnings()
    {
        string path = Path.Combine(TemporaryDirectory(), "missing.json");
        string? warning = null;

        var settings = SettingsStore.Load(path, message => warning = message);

        Assert.Equal(CleanUtilSettings.CurrentVersion, settings.Version);
        Assert.Empty(settings.ExcludedIds);
        Assert.Empty(settings.ExcludedCategories);
        Assert.Null(settings.DefaultRisk);
        Assert.Equal(5L * 1024 * 1024 * 1024, settings.LargeFileThresholdBytes);
        Assert.Null(warning);
    }

    [Fact]
    public void SaveAndLoadRoundTripEveryField()
    {
        string path = SettingsPath();

        var original = new CleanUtilSettings
        {
            ExcludedIds = ["pip-cache", "podman-*"],
            ExcludedCategories = ["Browser", "Development"],
            DefaultRisk = RiskLevel.Moderate,
            LargeFileThresholdBytes = 10L * 1024 * 1024 * 1024
        };

        SettingsStore.Save(original, path);
        var loaded = SettingsStore.Load(path);

        Assert.Equal(CleanUtilSettings.CurrentVersion, loaded.Version);
        Assert.Equal(original.ExcludedIds, loaded.ExcludedIds);
        Assert.Equal(original.ExcludedCategories, loaded.ExcludedCategories);
        Assert.Equal(RiskLevel.Moderate, loaded.DefaultRisk);
        Assert.Equal(original.LargeFileThresholdBytes, loaded.LargeFileThresholdBytes);
    }

    [Fact]
    public void SaveUsesMode0600AndLeavesNoTemporaryFile()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string path = SettingsPath();
        SettingsStore.Save(new CleanUtilSettings { ExcludedIds = ["trash"] }, path);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(path));
        Assert.Empty(Directory.GetFiles(
            Path.GetDirectoryName(path)!, "*.tmp", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void InvalidJsonIsIgnoredWithAWarning()
    {
        string path = SettingsPath();
        WritePrivate(path, "{ this is not json ");

        string? warning = null;
        var settings = SettingsStore.Load(path, message => warning = message);

        Assert.Empty(settings.ExcludedIds);
        Assert.NotNull(warning);
        Assert.Contains("settings", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnsupportedVersionIsIgnoredWithAWarning()
    {
        string path = SettingsPath();
        WritePrivate(
            path,
            """
            {
              "version": 99,
              "excludedIds": ["pip-cache"]
            }
            """);

        string? warning = null;
        var settings = SettingsStore.Load(path, message => warning = message);

        Assert.Empty(settings.ExcludedIds);
        Assert.NotNull(warning);
        Assert.Contains("version", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InsecurePermissionsAreIgnoredWithAWarning()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string path = SettingsPath();
        SettingsStore.Save(new CleanUtilSettings { ExcludedIds = ["pip-cache"] }, path);
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        string? warning = null;
        var settings = SettingsStore.Load(path, message => warning = message);

        Assert.Empty(settings.ExcludedIds);
        Assert.NotNull(warning);
        Assert.Contains("permissions", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadNormalizesWhitespaceDuplicatesAndInvalidThreshold()
    {
        string path = SettingsPath();
        WritePrivate(
            path,
            """
            {
              "version": 1,
              "excludedIds": ["  pip-cache  ", "PIP-CACHE", ""],
              "excludedCategories": [" Browser ", "browser"],
              "largeFileThresholdBytes": 0
            }
            """);

        var settings = SettingsStore.Load(path);

        Assert.Equal(["pip-cache"], settings.ExcludedIds);
        Assert.Equal(["Browser"], settings.ExcludedCategories);
        Assert.Equal(5L * 1024 * 1024 * 1024, settings.LargeFileThresholdBytes);
    }

    [Fact]
    public void SerializedSettingsNeverContainSecrets()
    {
        string json = SettingsStore.ToJson(new CleanUtilSettings
        {
            ExcludedIds = ["pip-cache"],
            ExcludedCategories = ["Browser"],
            DefaultRisk = RiskLevel.Safe,
            LargeFileThresholdBytes = 1024
        });

        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sudo", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IsExcludedMatchesIdsPatternsAndCategories()
    {
        var settings = new CleanUtilSettings
        {
            ExcludedIds = ["pip-*"],
            ExcludedCategories = ["browser"]
        };

        Assert.True(SettingsStore.IsExcluded(
            settings, Item("pip-cache", "Development caches")));
        Assert.True(SettingsStore.IsExcluded(
            settings, Item("firefox-cache", "Browser data")));
        Assert.False(SettingsStore.IsExcluded(
            settings, Item("trash", "Trash")));
    }

    [Fact]
    public void ConfiguredDefaultRiskOnlyFillsAMissingRiskOption()
    {
        var defaults = new CleanUtilSettings { DefaultRisk = RiskLevel.Moderate };

        var applied = CliApp.ApplySettings(
            CliOptions.Parse(["scan"]).Options!, defaults);

        Assert.True(applied.RisksExplicit);
        Assert.True(applied.Risks.SetEquals([RiskLevel.Safe, RiskLevel.Moderate]));

        var explicitRisk = CliApp.ApplySettings(
            CliOptions.Parse(["scan", "--risk", "advanced"]).Options!, defaults);

        Assert.True(explicitRisk.Risks.SetEquals([RiskLevel.Advanced]));
    }

    [Fact]
    public void NoConfigIgnoresTheSavedDefaultRisk()
    {
        var applied = CliApp.ApplySettings(
            CliOptions.Parse(["scan", "--no-config"]).Options!, loaded: null);

        Assert.True(applied.Risks.SetEquals(CliOptions.AllRisks));
        Assert.False(applied.RisksExplicit);
    }

    [Fact]
    public void PersistentExclusionsApplyToCliMatching()
    {
        var options = CliOptions.Parse(["scan"]).Options! with
        {
            Settings = new CleanUtilSettings { ExcludedIds = ["pip-cache"] }
        };

        Assert.False(CliOptions.Matches(Item("pip-cache", "Development"), options));
        Assert.True(CliOptions.Matches(Item("npm-cache", "Development"), options));
    }

    public void Dispose()
    {
        foreach (string directory in _temporaryDirectories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort for test scratch space.
            }
        }
    }

    private string TemporaryDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "clean-util-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _temporaryDirectories.Add(path);
        return path;
    }

    private static void WritePrivate(string path, string contents)
    {
        File.WriteAllText(path, contents);

        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(
                path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private string SettingsPath()
    {
        string path = Path.Combine(
            TemporaryDirectory(), "clean-util", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static ScanItem Item(string id, string category) => new()
    {
        Id = id,
        Category = category,
        TargetPathOrCommand = "/tmp/example",
        EstimatedBytes = 1,
        Risk = RiskLevel.Safe,
        Details = "test",
        Action = new CommandAction("true", false, [], "test")
    };
}
