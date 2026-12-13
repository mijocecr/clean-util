using System.Collections.Generic;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class CliReportTests
{
    private static readonly SystemProfile Profile = new()
    {
        DistroId = "test",
        DistroName = "Test",
        PrettyName = "Test Linux",
        VersionId = "1",
        PackageManager = "apt",
        RootFilesystem = "ext4",
        FilesystemSummary = "ext4"
    };

    [Fact]
    public void ScanReportCarriesStableIdsAndTheSelectedSummary()
    {
        var options = CliOptions.Parse(["scan", "--json"]).Options!;
        var items = new List<ScanItem>
        {
            Item("apt-cache", "Package cache (apt)", RiskLevel.Moderate, 2_000_000_000),
            Item("pip-cache", "Development (pip)", RiskLevel.Safe, 500_000_000)
        };

        var selection = CliOptions.Select(items, options);
        var report = CliReport.CreateScan(Profile, true, options, items.Count, selection);

        Assert.Equal(CliReport.SchemaVersion, report.SchemaVersion);
        Assert.Equal("scan", report.Command);
        Assert.Null(report.Confirmed);
        Assert.Equal(2, report.Summary.Matched);
        Assert.Equal(2, report.Summary.Selected);
        Assert.Equal(2_500_000_000L, report.Summary.EstimatedBytes);
        Assert.Equal("apt-cache", report.Items[0].Id);
        Assert.Equal("moderate", report.Items[0].Risk);
        Assert.Equal(2_000_000_000L, report.Items[0].EstimatedBytes);
        Assert.True(report.System.AdministratorAccess);
        Assert.Equal("apt", report.System.PackageManager);
    }

    [Fact]
    public void ScanReportRedactsSecretsInCommands()
    {
        var options = CliOptions.Parse(["scan", "--json"]).Options!;
        var item = Item("secret-item", "Custom", RiskLevel.Advanced, 1);
        item = new ScanItem
        {
            Id = item.Id,
            Category = item.Category,
            TargetPathOrCommand = item.TargetPathOrCommand,
            EstimatedBytes = item.EstimatedBytes,
            Risk = item.Risk,
            Details = item.Details,
            Action = new CommandAction(
                "tool --password=hunter2 https://user:urlpass@example.invalid/api",
                asRoot: true,
                measurementPaths: ["/var/lib/secret"],
                description: "Remove something")
        };

        var report = CliReport.CreateScan(
            Profile,
            false,
            options,
            1,
            CliOptions.Select([item], options));

        Assert.DoesNotContain("hunter2", report.Items[0].Action.Commands[0]);
        Assert.DoesNotContain("urlpass", report.Items[0].Action.Commands[0]);
        Assert.Equal(["/var/lib/secret"], report.Items[0].Action.MeasurementPaths);
    }

    [Fact]
    public void CleanReportMapsExecutionResultsAndFreedBytes()
    {
        var options = CliOptions.Parse(["clean", "--json"]).Options!;
        var succeeded = Item("pip-cache", "Development (pip)", RiskLevel.Safe, 100);
        var failed = Item("trash", "Trash", RiskLevel.Safe, 50);
        var selection = CliOptions.Select([succeeded, failed], options);
        var executed = new List<CliExecutedItem>
        {
            new(succeeded, new CleanupItemResult(true, 80, 20, "cleaned")),
            new(failed, new CleanupItemResult(false, 0, 50, "permission denied"))
        };

        var report = CliReport.CreateClean(
            Profile, true, options, 2, selection, confirmed: true, executed);

        Assert.Equal("clean", report.Command);
        Assert.True(report.Confirmed);
        Assert.Equal(1, report.Summary.Succeeded);
        Assert.Equal(1, report.Summary.Failed);
        Assert.Equal(80, report.Summary.FreedBytes);
        Assert.Equal("cleaned", report.Items[0].Result!.Message);
        Assert.Equal("permission denied", report.Items[1].Result!.Message);
        Assert.False(report.Items[1].Result!.Success);
    }

    [Fact]
    public void CleanReportSeparatesSkippedFromFailed()
    {
        var options = CliOptions.Parse(["clean", "--json", "--risk", "all"]).Options!;
        var item = Item("pkg-cache-pacman", "Package cache (pacman)", RiskLevel.Moderate, 100);
        var selection = CliOptions.Select([item], options);
        var executed = new List<CliExecutedItem>
        {
            new(item, new CleanupItemResult(
                Success: false,
                FreedBytes: 0,
                RemainingBytes: 100,
                Message: "pacman is running (/var/lib/pacman/db.lck exists).",
                Skipped: true))
        };

        var report = CliReport.CreateClean(
            Profile, true, options, 1, selection, confirmed: true, executed);

        Assert.Equal(0, report.Summary.Succeeded);
        Assert.Equal(1, report.Summary.Skipped);
        Assert.Equal(0, report.Summary.Failed);
        Assert.True(report.Items[0].Result!.Skipped);
        Assert.Contains("pacman", report.Items[0].Result!.Message);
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
            Action = new CommandAction(
                "rm -rf /tmp/" + id,
                asRoot: false,
                measurementPaths: ["/tmp/" + id],
                description: "Remove " + id)
        };
    }
}
