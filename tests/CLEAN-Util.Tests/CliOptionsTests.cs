using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using Xunit;

namespace CLEAN_Util.Tests;

public class CliOptionsTests
{
    [Fact]
    public void NoArgumentsShowTheGeneralHelp()
    {
        var result = CliOptions.Parse([]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Help, result.Options!.Command);
        Assert.Null(result.Options.HelpTopic);
    }

    [Fact]
    public void OptionsWithoutACommandDefaultToScan()
    {
        var result = CliOptions.Parse(["--json", "--no-sudo"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Scan, result.Options!.Command);
        Assert.True(result.Options.Json);
        Assert.True(result.Options.NoSudo);
    }

    [Fact]
    public void ScanSelectsEveryRiskByDefaultAndCleanSelectsSafeOnly()
    {
        var scan = CliOptions.Parse(["scan"]).Options!;
        var clean = CliOptions.Parse(["clean"]).Options!;

        Assert.True(CliOptions.AllRisks.SetEquals(scan.Risks));
        Assert.False(scan.RisksExplicit);
        Assert.True(CliOptions.SafeRisk.SetEquals(clean.Risks));
        Assert.False(clean.RisksExplicit);
    }

    [Theory]
    [InlineData("--scan", CliCommand.Scan)]
    [InlineData("--dry-run", CliCommand.Scan)]
    [InlineData("--clean-safe", CliCommand.Clean)]
    [InlineData("SCAN", CliCommand.Scan)]
    [InlineData("Clean", CliCommand.Clean)]
    public void LegacyAndCaseInsensitiveCommandsStillWork(
        string argument,
        CliCommand expected)
    {
        var result = CliOptions.Parse([argument]);

        Assert.True(result.Success);
        Assert.Equal(expected, result.Options!.Command);
    }

    [Fact]
    public void LegacyDryRunScansWithoutChangingAnything()
    {
        var options = CliOptions.Parse(["--dry-run"]).Options!;

        Assert.Equal(CliCommand.Scan, options.Command);
        Assert.True(options.DryRun);
    }

    [Fact]
    public void HelpAcceptsACommandTopic()
    {
        var result = CliOptions.Parse(["help", "clean"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Help, result.Options!.Command);
        Assert.Equal(CliCommand.Clean, result.Options.HelpTopic);
        Assert.True(result.Options.ShowHelp);
    }

    [Fact]
    public void HelpAfterACommandKeepsThatCommandAsTopic()
    {
        var result = CliOptions.Parse(["clean", "--help"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Help, result.Options!.Command);
        Assert.Equal(CliCommand.Clean, result.Options.HelpTopic);
    }

    [Fact]
    public void VersionWinsOverASelectedCommand()
    {
        var result = CliOptions.Parse(["scan", "--version"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Version, result.Options!.Command);
    }

    [Fact]
    public void RisksCanBeCombined()
    {
        var options = CliOptions.Parse(
            ["scan", "--risk", "safe,advanced", "-r", "moderate"]).Options!;

        Assert.True(options.RisksExplicit);
        Assert.True(CliOptions.AllRisks.SetEquals(options.Risks));
    }

    [Fact]
    public void AllAndSafeAreShorthands()
    {
        var all = CliOptions.Parse(["scan", "--all"]).Options!;
        var safe = CliOptions.Parse(["clean", "--safe"]).Options!;

        Assert.True(CliOptions.AllRisks.SetEquals(all.Risks));
        Assert.True(CliOptions.SafeRisk.SetEquals(safe.Risks));
    }

    [Fact]
    public void RiskSelectionRejectsUnknownLevels()
    {
        var result = CliOptions.Parse(["scan", "--risk", "reckless"]);

        Assert.False(result.Success);
        Assert.Contains("Unknown risk level", result.Error);
    }

    [Fact]
    public void FiltersAreParsedFromCommaSeparatedLists()
    {
        var options = CliOptions.Parse(
        [
            "scan",
            "--id", "pip-cache,podman-*",
            "--category", "browser,development",
            "--exclude", "firefox-cache,Trash",
            "--min-size", "1GiB",
            "--limit", "5"
        ]).Options!;

        Assert.Equal(["pip-cache", "podman-*"], options.Ids);
        Assert.Equal(["browser", "development"], options.Categories);
        Assert.Equal(["firefox-cache", "Trash"], options.Excludes);
        Assert.Equal(1L << 30, options.MinBytes);
        Assert.Equal(5, options.Limit);
    }

    [Fact]
    public void InlineValuesAreSupported()
    {
        var options = CliOptions.Parse(
            ["scan", "--risk=safe", "--min-size=2GB", "--limit=3"]).Options!;

        Assert.True(CliOptions.SafeRisk.SetEquals(options.Risks));
        Assert.Equal(2_000_000_000L, options.MinBytes);
        Assert.Equal(3, options.Limit);
    }

    [Theory]
    [InlineData("--min-size", "many")]
    [InlineData("--min-size", "-1")]
    [InlineData("--limit", "0")]
    [InlineData("--limit", "-2")]
    [InlineData("--limit", "many")]
    public void InvalidFilterValuesAreRejected(string option, string value)
    {
        var result = CliOptions.Parse(["scan", option, value]);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void OptionsThatNeedAValueReportAMissingValue()
    {
        var result = CliOptions.Parse(["scan", "--min-size"]);

        Assert.False(result.Success);
        Assert.Contains("requires a value", result.Error);
    }

    [Fact]
    public void ConflictingCommandsAreRejected()
    {
        var result = CliOptions.Parse(["scan", "clean"]);

        Assert.False(result.Success);
        Assert.Contains("Conflicting commands", result.Error);
    }

    [Fact]
    public void UnknownCommandsAndOptionsAreRejected()
    {
        Assert.False(CliOptions.Parse(["frobnicate"]).Success);
        Assert.False(CliOptions.Parse(["scan", "--frobnicate"]).Success);
    }

    [Fact]
    public void YesOnlyAppliesToClean()
    {
        Assert.False(CliOptions.Parse(["scan", "--yes"]).Success);
        Assert.True(CliOptions.Parse(["clean", "--yes"]).Options!.AssumeYes);
    }

    [Theory]
    [InlineData("safe", RiskLevel.Safe)]
    [InlineData("moderate", RiskLevel.Moderate)]
    [InlineData("advanced", RiskLevel.Advanced)]
    public void CleanNeverAddsUnrequestedRiskLevels(string risk, RiskLevel expected)
    {
        var options = CliOptions.Parse(["clean", "--risk", risk]).Options!;

        Assert.Single(options.Risks);
        Assert.Contains(expected, options.Risks);
    }

    [Fact]
    public void SelectionSortsBySizeAndAppliesTheLimit()
    {
        var small = Item("small", "Browser", RiskLevel.Safe, 10);
        var large = Item("large", "Development", RiskLevel.Safe, 300);
        var medium = Item("medium", "Development", RiskLevel.Safe, 200);

        var options = CliOptions.Parse(["scan", "--limit", "2"]).Options!;
        var selection = CliOptions.Select([medium, small, large], options);

        Assert.Equal(["large", "medium", "small"], Ids(selection.Matched));
        Assert.Equal(["large", "medium"], Ids(selection.Selected));
    }

    [Fact]
    public void LimitSelectsTheLargestItems()
    {
        var options = CliOptions.Parse(["scan", "--limit", "1"]).Options!;
        var selection = CliOptions.Select(
            [Item("small", "Browser", RiskLevel.Safe, 10),
             Item("large", "Browser", RiskLevel.Safe, 100)],
            options);

        Assert.Equal(2, selection.Matched.Count);
        Assert.Equal(["large"], Ids(selection.Selected));
    }

    [Fact]
    public void FiltersMatchRiskCategoryIdAndSize()
    {
        var options = CliOptions.Parse(
        [
            "scan",
            "--risk", "moderate",
            "--category", "container",
            "--id", "podman-*",
            "--min-size", "1MB"
        ]).Options!;

        var match = Item("podman-image-abc", "Container (Podman)", RiskLevel.Moderate, 2_000_000);
        var wrongRisk = Item("podman-image-def", "Container (Podman)", RiskLevel.Safe, 2_000_000);
        var wrongId = Item("docker-image-abc", "Container (Docker)", RiskLevel.Moderate, 2_000_000);
        var tooSmall = Item("podman-image-ghi", "Container (Podman)", RiskLevel.Moderate, 10);

        Assert.True(CliOptions.Matches(match, options));
        Assert.False(CliOptions.Matches(wrongRisk, options));
        Assert.False(CliOptions.Matches(wrongId, options));
        Assert.False(CliOptions.Matches(tooSmall, options));
    }

    [Fact]
    public void IdsMatchExactlyByPrefixOrWithWildcards()
    {
        Assert.True(CliOptions.IdMatches("pip-cache", "pip-cache"));
        Assert.True(CliOptions.IdMatches("pip-cache", "pip"));
        Assert.True(CliOptions.IdMatches("pip-cache", "PIP-*"));
        Assert.True(CliOptions.IdMatches("podman-container-abc", "podman-*-abc"));
        Assert.False(CliOptions.IdMatches("pip-cache", "podman-*"));
        Assert.False(CliOptions.IdMatches("pip-cache", "   "));
    }

    [Fact]
    public void ExcludesMatchIdsAndCategories()
    {
        var options = CliOptions.Parse(
            ["scan", "--exclude", "firefox*,Trash"]).Options!;

        Assert.False(CliOptions.Matches(
            Item("firefox-cache", "Browser", RiskLevel.Safe, 10), options));
        Assert.False(CliOptions.Matches(
            Item("trash", "Trash", RiskLevel.Safe, 10), options));
        Assert.True(CliOptions.Matches(
            Item("pip-cache", "Development", RiskLevel.Safe, 10), options));
    }

    [Fact]
    public void ConfigParsesPersistentEdits()
    {
        var options = CliOptions.Parse(
        [
            "config",
            "--exclude-id", "pip-cache,podman-*",
            "--exclude-category", "Browser,Development",
            "--default-risk", "moderate",
            "--large-file-threshold", "10GB"
        ]).Options!;

        Assert.Equal(CliCommand.Config, options.Command);
        Assert.Equal(["pip-cache", "podman-*"], options.AddExcludedIds);
        Assert.Equal(["Browser", "Development"], options.AddExcludedCategories);
        Assert.True(options.DefaultRiskSpecified);
        Assert.Equal(RiskLevel.Moderate, options.DefaultRisk);
        Assert.True(options.LargeFileThresholdSpecified);
        Assert.Equal(10_000_000_000, options.LargeFileThresholdBytes);
    }

    [Fact]
    public void ConfigAcceptsAllAsTheDefaultRiskAndCanReset()
    {
        var options = CliOptions.Parse(
            ["config", "--default-risk", "all", "--reset"]).Options!;

        Assert.True(options.DefaultRiskSpecified);
        Assert.Null(options.DefaultRisk);
        Assert.True(options.ResetSettings);
    }

    [Fact]
    public void SettingsEditsOnlyApplyToConfig()
    {
        var result = CliOptions.Parse(["scan", "--exclude-id", "pip-cache"]);

        Assert.False(result.Success);
        Assert.Contains("config command", result.Error);
    }

    [Fact]
    public void NoConfigCannotBeCombinedWithConfig()
    {
        var result = CliOptions.Parse(["config", "--no-config"]);

        Assert.False(result.Success);
        Assert.Contains("--no-config", result.Error);
    }

    [Fact]
    public void ConfigCanBeAHelpTopic()
    {
        var result = CliOptions.Parse(["help", "config"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Config, result.Options!.HelpTopic);
    }

    [Fact]
    public void AnEmptySelectionIsNotAnError()
    {
        var options = CliOptions.Parse(["clean", "--id", "missing-id"]).Options!;
        var selection = CliOptions.Select(
            [Item("pip-cache", "Development", RiskLevel.Safe, 10)], options);

        Assert.Empty(selection.Matched);
        Assert.Empty(selection.Selected);
    }


    [Fact]
    public void Parse_DoctorCommand()
    {
        var result = CliOptions.Parse(["doctor"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Doctor, result.Options!.Command);
    }

    [Fact]
    public void Parse_DoctorJson()
    {
        var result = CliOptions.Parse(["doctor", "--json"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Doctor, result.Options!.Command);
        Assert.True(result.Options.Json);
    }

    [Fact]
    public void Parse_DoctorRejectsScanFilters()
    {
        var result = CliOptions.Parse(["doctor", "--safe"]);

        Assert.False(result.Success);
        Assert.Contains("doctor", result.Error!, StringComparison.OrdinalIgnoreCase);
    }
    private static IReadOnlyList<string> Ids(IEnumerable<ScanItem> items)
    {
        var result = new List<string>();
        foreach (var item in items)
        {
            result.Add(item.Id);
        }

        return result;
    }

    private static ScanItem Item(
        string id,
        string category,
        RiskLevel risk,
        long bytes)
    {
        return new ScanItem
        {
            Id = id,
            Category = category,
            TargetPathOrCommand = "/tmp/" + id,
            EstimatedBytes = bytes,
            Risk = risk,
            Details = "test",
            Action = new NoopAction()
        };
    }

    private sealed class NoopAction : CleanupAction
    {
        public override string Description => "do nothing";

        public override Task<CleanupActionResult> ExecuteAsync(
            IProgress<string> progress,
            CancellationToken cancellationToken) =>
            Task.FromResult(CleanupActionResult.Ok("nothing to do"));
    }
}
