using System;
using System.IO;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Exercises the CLI config command against an isolated XDG_CONFIG_HOME. A
/// second load simulates a restart: the saved exclusions must still apply.
/// </summary>
public class SettingsIntegrationTests
{
    [Fact]
    public void DefaultPathHonorsXdgConfigHome()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();

        Assert.Equal(
            Path.Combine(sandbox.Home, ".config", "clean-util", "settings.json"),
            SettingsStore.DefaultPath);
    }

    [Fact]
    public async Task ConfigCommandPersistsExclusionsForTheNextRun()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();

        int exit = await CliApp.RunAsync(
        [
            "config",
            "--exclude-id", "pip-cache,podman-*",
            "--exclude-category", "Browser",
            "--default-risk", "moderate",
            "--large-file-threshold", "8GB"
        ]);

        Assert.Equal(CliApp.ExitSuccess, exit);

        string path = Path.Combine(
            sandbox.Home, ".config", "clean-util", "settings.json");
        Assert.True(File.Exists(path), $"Expected settings at {path}.");

        var loaded = SettingsStore.Load(path);
        Assert.Equal(["pip-cache", "podman-*"], loaded.ExcludedIds);
        Assert.Equal(["Browser"], loaded.ExcludedCategories);
        Assert.Equal(RiskLevel.Moderate, loaded.DefaultRisk);
        Assert.Equal(8_000_000_000, loaded.LargeFileThresholdBytes);

        var options = CliOptions.Parse(["scan"]).Options! with { Settings = loaded };
        Assert.False(CliOptions.Matches(Item("pip-cache", "Development"), options));
        Assert.False(CliOptions.Matches(Item("firefox-cache", "Browser"), options));
        Assert.True(CliOptions.Matches(Item("trash", "Trash"), options));
    }

    [Fact]
    public async Task ConfigJsonKeepsStdoutMachineReadableWhenItSaves()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        var original = Console.Out;
        var captured = new StringWriter();

        try
        {
            Console.SetOut(captured);
            int exit = await CliApp.RunAsync(
                ["config", "--json", "--exclude-id", "pip-cache"]);

            Assert.Equal(CliApp.ExitSuccess, exit);
        }
        finally
        {
            Console.SetOut(original);
        }

        string output = captured.ToString().Trim();
        Assert.StartsWith("{", output, StringComparison.Ordinal);
        Assert.Contains("\"excludedIds\"", output, StringComparison.Ordinal);
        Assert.Contains("pip-cache", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigResetDiscardsEverySavedValue()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        SettingsStore.Save(
            new CleanUtilSettings
            {
                ExcludedIds = ["pip-cache"],
                ExcludedCategories = ["Browser"],
                DefaultRisk = RiskLevel.Advanced,
                LargeFileThresholdBytes = 1024
            });

        int exit = await CliApp.RunAsync(["config", "--reset"]);

        Assert.Equal(CliApp.ExitSuccess, exit);

        var loaded = SettingsStore.Load();
        Assert.Empty(loaded.ExcludedIds);
        Assert.Empty(loaded.ExcludedCategories);
        Assert.Null(loaded.DefaultRisk);
        Assert.Equal(5L * 1024 * 1024 * 1024, loaded.LargeFileThresholdBytes);
    }

    private static ScanItem Item(string id, string category) => new()
    {
        Id = id,
        Category = category,
        TargetPathOrCommand = "/tmp/example",
        EstimatedBytes = 1,
        Risk = RiskLevel.Safe,
        Details = "integration test",
        Action = new CommandAction("true", false, [], "test")
    };
}
