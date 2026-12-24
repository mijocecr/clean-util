using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class DiskUsageAuditTests
{
    [Fact]
    public void TryParseDuLineReadsTabSeparatedSizeAndPathWithSpaces()
    {
        Assert.True(DiskUsageAudit.TryParseDuLine(
            "123456789\t/home/miguel/My Folder/file.bin", out var entry));
        Assert.Equal(123456789, entry.Bytes);
        Assert.Equal("/home/miguel/My Folder/file.bin", entry.Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("123456789")]
    [InlineData("not-a-number\t/home")]
    [InlineData("-1\t/home")]
    [InlineData("123\trelative/path")]
    public void TryParseDuLineRejectsMalformedOutput(string line)
    {
        Assert.False(DiskUsageAudit.TryParseDuLine(line, out _));
    }

    [Fact]
    public void SelectTopEntriesDropsMountRootsAppliesFloorAndSortsBySize()
    {
        string[] roots = ["/", "/home", "/var/cache"];
        var entries = new[]
        {
            new DiskUsageEntry("/", 200_000_000_000),
            new DiskUsageEntry("/usr", 30_000_000_000),
            new DiskUsageEntry("/home", 124_000_000_000),
            new DiskUsageEntry("/home/miguel", 120_000_000_000),
            new DiskUsageEntry("/home/miguel", 120_000_000_000),
            new DiskUsageEntry("/var/cache", 4_096),
            new DiskUsageEntry("/home/miguel/tiny", 50_000_000)
        };

        var selected = DiskUsageAudit.SelectTopEntries(
            entries, roots, top: 2, minBytes: 100_000_000);

        Assert.Equal(2, selected.Count);
        Assert.Equal("/home/miguel", selected[0].Path);
        Assert.Equal(120_000_000_000, selected[0].Bytes);
        Assert.Equal("/usr", selected[1].Path);
    }

    [Fact]
    public void SelectTopEntriesSkipsDescendantsThatRepeatTheirParentsBytes()
    {
        string[] roots = ["/"];
        var entries = new[]
        {
            new DiskUsageEntry("/home/miguel", 100_000_000_000),
            new DiskUsageEntry("/home/miguel/.local", 42_000_000_000),
            new DiskUsageEntry("/home/miguel/.local/share", 42_000_000_000),
            new DiskUsageEntry("/home/miguel/.local/share/Steam", 21_000_000_000),
            new DiskUsageEntry("/home/miguel/.cache", 17_000_000_000),
            new DiskUsageEntry("/home/miguel/.cache/yay", 8_000_000_000)
        };

        var selected = DiskUsageAudit.SelectTopEntries(
            entries, roots, top: 25, minBytes: 100_000_000);

        Assert.DoesNotContain(
            selected, entry => entry.Path == "/home/miguel/.local/share");
        Assert.Contains(
            selected, entry => entry.Path == "/home/miguel/.local/share/Steam");
        Assert.Contains(
            selected, entry => entry.Path == "/home/miguel/.cache/yay");
        Assert.Equal(5, selected.Count);
    }

    [Theory]
    [InlineData("/dev/nvme0n1p2[/@home]", "/dev/nvme0n1p2", true)]
    [InlineData("/dev/nvme0n1p2", "/dev/nvme0n1p2", true)]
    [InlineData("/dev/sda1[/backup]", "/dev/nvme0n1p2", false)]
    public void SameDeviceIgnoresBtrfsSubvolumeSuffix(
        string source,
        string rootDevice,
        bool expected)
    {
        Assert.Equal(expected, DiskUsageAudit.SameDevice(source, rootDevice));
    }

    [Fact]
    public void UsageCommandAcceptsOnlyBreakdownOptions()
    {
        var result = CliOptions.Parse(
            ["usage", "--limit", "40", "--min-size", "500MB", "--json", "--no-sudo"]);

        Assert.True(result.Success);
        Assert.Equal(CliCommand.Usage, result.Options!.Command);
        Assert.Equal(40, result.Options.Limit);
        Assert.Equal(500_000_000, result.Options.MinBytes);
        Assert.True(result.Options.Json);
        Assert.True(result.Options.NoSudo);
    }

    [Theory]
    [InlineData("--risk", "safe")]
    [InlineData("--id", "yay-cache")]
    [InlineData("--dry-run", null)]
    [InlineData("--no-config", null)]
    public void UsageCommandRejectsScanFilters(string option, string? value)
    {
        string[] args = value is null
            ? ["usage", option]
            : ["usage", option, value];
        var result = CliOptions.Parse(args);

        Assert.False(result.Success);
        Assert.Contains("usage command", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeHiddenSeparatesSavedExclusionsFromRiskFilters()
    {
        var settings = new CleanUtilSettings
        {
            ExcludedCategories = ["Development"]
        };
        var options = CliOptions.Parse(["scan", "--safe"]).Options! with
        {
            Settings = settings
        };

        var items = new[]
        {
            Item("nuget-cache", "Development (NuGet)", 5_000_000_000, RiskLevel.Safe),
            Item("pacman-cache", "Package cache (pacman)", 2_000_000_000, RiskLevel.Moderate),
            Item("yay-cache", "Package cache (yay)", 8_000_000_000, RiskLevel.Safe)
        };

        var hidden = CliOptions.DescribeHidden(items, options);

        Assert.Equal(1, hidden.ExcludedCount);
        Assert.Equal(5_000_000_000, hidden.ExcludedBytes);
        Assert.Equal(1, hidden.RiskCount);
        Assert.Equal(2_000_000_000, hidden.RiskBytes);
        Assert.Equal(0, hidden.OtherFilterCount);
        Assert.Equal(7_000_000_000, hidden.TotalBytes);
    }

    [Fact]
    public void HelpIncludesUsageCommand()
    {
        var writer = new StringWriter();
        CliHelp.Print(writer, CliCommand.Usage);
        var text = writer.ToString();

        Assert.Contains("CLEAN-Util usage", text);
        Assert.Contains("--limit", text);
        Assert.Contains("--min-size", text);

        var general = new StringWriter();
        CliHelp.Print(general, CliCommand.Help);
        Assert.Contains("usage         Show where disk space is used", general.ToString());
    }

    private static ScanItem Item(
        string id,
        string category,
        long bytes,
        RiskLevel risk)
    {
        return new ScanItem
        {
            Id = id,
            Category = category,
            TargetPathOrCommand = "/tmp/" + id,
            Details = "test",
            EstimatedBytes = bytes,
            Risk = risk,
            Action = new CommandAction(
                "true", asRoot: false, [], description: "test")
        };
    }
}
