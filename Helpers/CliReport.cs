using System;
using System.Collections.Generic;
using System.Linq;
using CLEAN_Util.Models;
using CLEAN_Util.Services;

namespace CLEAN_Util.Helpers;

/// <summary>Machine-readable report printed by --json.</summary>
internal sealed record CliReportData(
    int SchemaVersion,
    string Command,
    bool DryRun,
    bool? Confirmed,
    CliReportSystem System,
    CliReportSummary Summary,
    IReadOnlyList<CliReportItem> Items);

internal sealed record CliReportSystem(
    string DistroId,
    string DistroName,
    string PrettyName,
    string VersionId,
    string PackageManager,
    string PackageManagerLabel,
    string RootFilesystem,
    bool AdministratorAccess);

internal sealed record CliReportSummary(
    int Candidates,
    int Matched,
    int Selected,
    long EstimatedBytes,
    string Estimated,
    int Succeeded,
    int Skipped,
    int Failed,
    long FreedBytes,
    string Freed,
    CliHiddenReport? Hidden);

internal sealed record CliHiddenReport(
    int ExcludedCount,
    long ExcludedBytes,
    int RiskCount,
    long RiskBytes,
    int OtherFilterCount,
    long OtherFilterBytes);

internal sealed record CliReportItem(
    string Id,
    string Category,
    string Target,
    string Details,
    string Risk,
    long EstimatedBytes,
    string Estimated,
    bool RequiresRoot,
    CliReportAction Action,
    CliReportResult? Result);

internal sealed record CliReportAction(
    string Description,
    IReadOnlyList<string> Commands,
    IReadOnlyList<string> Paths,
    IReadOnlyList<string> MeasurementPaths);

internal sealed record CliReportResult(
    bool Success,
    bool Skipped,
    long FreedBytes,
    string Freed,
    long RemainingBytes,
    string Remaining,
    string Message);

internal sealed record CliExecutedItem(ScanItem Item, CleanupItemResult Result);

internal static class CliReport
{
    // Version 2 adds the separate "skipped" counters and per-item flag used
    // when a package manager is busy.
    public const int SchemaVersion = 2;

    public static CliReportData CreateScan(
        SystemProfile profile,
        bool canUseRoot,
        CliOptions options,
        int candidates,
        CliSelection selection,
        CliHiddenSummary? hidden = null)
    {
        return Create(
            command: "scan",
            profile,
            canUseRoot,
            options,
            candidates,
            selection,
            confirmed: null,
            executed: Array.Empty<CliExecutedItem>(),
            hidden);
    }

    public static CliReportData CreateClean(
        SystemProfile profile,
        bool canUseRoot,
        CliOptions options,
        int candidates,
        CliSelection selection,
        bool confirmed,
        IReadOnlyList<CliExecutedItem> executed)
    {
        return Create(
            command: "clean",
            profile,
            canUseRoot,
            options,
            candidates,
            selection,
            confirmed,
            executed);
    }

    public static string RiskName(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => "safe",
        RiskLevel.Moderate => "moderate",
        _ => "advanced"
    };

    private static CliReportData Create(
        string command,
        SystemProfile profile,
        bool canUseRoot,
        CliOptions options,
        int candidates,
        CliSelection selection,
        bool? confirmed,
        IReadOnlyList<CliExecutedItem> executed,
        CliHiddenSummary? hidden = null)
    {
        var results = executed.ToDictionary(
            item => item.Item.Id, item => item.Result, StringComparer.Ordinal);

        var items = selection.Selected
            .Select(item => CreateItem(item, results.GetValueOrDefault(item.Id)))
            .ToList();

        long estimated = selection.Selected.Sum(item => item.EstimatedBytes);
        long freed = executed.Sum(item => item.Result.FreedBytes);
        int succeeded = executed.Count(item => item.Result.Success && !item.Result.Skipped);
        int skipped = executed.Count(item => item.Result.Skipped);
        int failed = executed.Count - succeeded - skipped;

        return new CliReportData(
            SchemaVersion,
            command,
            options.DryRun,
            confirmed,
            new CliReportSystem(
                profile.DistroId,
                profile.DistroName,
                profile.PrettyName,
                profile.VersionId,
                profile.PackageManager,
                profile.HasPackageManager
                    ? PackageManagerCatalog.GetDisplayName(profile.PackageManager)
                    : "none",
                profile.RootFilesystem ?? string.Empty,
                canUseRoot),
            new CliReportSummary(
                candidates,
                selection.Matched.Count,
                selection.Selected.Count,
                estimated,
                ByteFormatter.Format(estimated),
                succeeded,
                skipped,
                failed,
                freed,
                ByteFormatter.Format(freed),
                hidden is null
                    ? null
                    : new CliHiddenReport(
                        hidden.ExcludedCount,
                        hidden.ExcludedBytes,
                        hidden.RiskCount,
                        hidden.RiskBytes,
                        hidden.OtherFilterCount,
                        hidden.OtherFilterBytes)),
            items);
    }

    private static CliReportItem CreateItem(
        ScanItem item,
        CleanupItemResult? result)
    {
        return new CliReportItem(
            item.Id,
            item.Category,
            item.TargetPathOrCommand,
            item.Details,
            RiskName(item.Risk),
            item.EstimatedBytes,
            ByteFormatter.Format(item.EstimatedBytes),
            item.RequiresRoot,
            new CliReportAction(
                item.Action.Description,
                item.Action.Commands
                    .Select(ShellHelper.RedactSecrets)
                    .ToList(),
                item.Action.PreviewPaths,
                item.Action.MeasurementPaths),
            result is null
                ? null
                : new CliReportResult(
                    result.Success,
                    result.Skipped,
                    result.FreedBytes,
                    ByteFormatter.Format(result.FreedBytes),
                    result.RemainingBytes,
                    ByteFormatter.Format(result.RemainingBytes),
                    result.Message));
    }
}
