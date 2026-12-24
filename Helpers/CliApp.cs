using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;
using CLEAN_Util.Services;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Command-line entry point. It shares the same scanners, executor and sudo
/// flow as the GUI, so every action prints the real target before running.
/// </summary>
public static class CliApp
{
    public const int ExitSuccess = 0;
    public const int ExitFailure = 1;
    public const int ExitUsage = 2;
    public const int ExitCancelled = 3;
    public const int ExitInterrupted = 130;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task<int> RunAsync(string[] args)
    {
        var parsed = CliOptions.Parse(args);

        if (!parsed.Success)
        {
            Console.Error.WriteLine($"error: {parsed.Error}");
            Console.Error.WriteLine();
            CliHelp.Print(Console.Error, CliCommand.Help);
            return ExitUsage;
        }

        var options = parsed.Options!;

        if (options.Command == CliCommand.Help)
        {
            CliHelp.Print(Console.Out, options.HelpTopic);
            return ExitSuccess;
        }

        if (options.ShowHelp)
        {
            CliHelp.Print(Console.Out, options.Command);
            return ExitSuccess;
        }

        if (options.Command == CliCommand.Version)
        {
            Console.Out.WriteLine($"CLEAN-Util {GetVersion()}");
            return ExitSuccess;
        }

        if (options.Command == CliCommand.Config)
        {
            return RunConfig(options);
        }

        if (options.Command == CliCommand.Doctor)
        {
            return await RunDoctorAsync(options);
        }

        if (options.Command == CliCommand.Usage)
        {
            return await RunUsageAsync(options);
        }

        options = ApplySettings(options);
        var output = new CliOutput(options);

        return options.Command == CliCommand.Clean
            ? await RunCleanAsync(options, output)
            : await RunScanAsync(options, output);
    }

    private static CliOptions ApplySettings(CliOptions options) =>
        ApplySettings(options, loaded: null);

    /// <summary>
    /// Applies saved defaults. Tests can pass <paramref name="loaded"/> to
    /// avoid the filesystem; the public entry point loads the real file.
    /// </summary>
    internal static CliOptions ApplySettings(
        CliOptions options,
        CleanUtilSettings? loaded)
    {
        CleanUtilSettings settings = loaded ?? new();

        if (loaded is null && !options.NoConfig)
        {
            settings = SettingsStore.Load(
                warning: warning => Console.Error.WriteLine($"[WARN] {warning}"));
        }

        var applied = options with { Settings = settings };

        // A configured default only fills the gap when the user did not pass
        // --risk/--safe/--all on this invocation.
        if (settings.DefaultRisk is { } defaultRisk && !options.RisksExplicit)
        {
            applied = applied with
            {
                Risks = CliOptions.RisksUpTo(defaultRisk),
                RisksExplicit = true
            };
        }

        return applied;
    }

    /// <summary>
    /// Prints or edits the persistent settings. It never asks for sudo and
    /// never stores secrets: only exclusions and user preferences.
    /// </summary>
    private static int RunConfig(CliOptions options)
    {
        string path = SettingsStore.DefaultPath;
        var settings = SettingsStore.Load(
            warning: warning => Console.Error.WriteLine($"[WARN] {warning}"));

        if (options.ResetSettings)
        {
            settings = new CleanUtilSettings();
        }

        if (options.DefaultRiskSpecified)
        {
            settings = settings with { DefaultRisk = options.DefaultRisk };
        }

        if (options.LargeFileThresholdSpecified)
        {
            settings = settings with
            {
                LargeFileThresholdBytes = options.LargeFileThresholdBytes
            };
        }

        settings = settings with
        {
            ExcludedIds = Merge(settings.ExcludedIds, options.AddExcludedIds),
            ExcludedCategories = Merge(
                settings.ExcludedCategories, options.AddExcludedCategories)
        };

        bool changed =
            options.ResetSettings ||
            options.DefaultRiskSpecified ||
            options.LargeFileThresholdSpecified ||
            options.AddExcludedIds.Count > 0 ||
            options.AddExcludedCategories.Count > 0;

        if (changed)
        {
            try
            {
                SettingsStore.Save(settings, path);
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"error: could not save settings: {ex.Message}");
                return ExitFailure;
            }

            if (options.Json)
            {
                // Keep stdout machine-readable even when the command edits.
                Console.Error.WriteLine($"Saved settings to {path}");
            }
            else
            {
                Console.Out.WriteLine($"Saved settings to {path}");
                Console.Out.WriteLine();
            }
        }

        if (options.Json)
        {
            Console.Out.WriteLine(SettingsStore.ToJson(settings));
            return ExitSuccess;
        }

        Console.Out.WriteLine($"Settings file: {path}");
        Console.Out.WriteLine(
            $"Excluded IDs: {JoinOrNone(settings.ExcludedIds)}");
        Console.Out.WriteLine(
            $"Excluded categories: {JoinOrNone(settings.ExcludedCategories)}");
        Console.Out.WriteLine(
            $"Default risk: {settings.DefaultRisk?.ToString() ?? "tool default (safe)"}");

        double gigabytes = settings.LargeFileThresholdBytes /
                           (1024d * 1024d * 1024d);
        Console.Out.WriteLine(
            "Large-file threshold: " +
            string.Format(CultureInfo.InvariantCulture, "{0:0.##} GiB", gigabytes));

        return ExitSuccess;
    }

    private static string[] Merge(
        IEnumerable<string> existing,
        IEnumerable<string> added) =>
        existing
            .Concat(added)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string JoinOrNone(IEnumerable<string> values)
    {
        string joined = string.Join(", ", values);
        return joined.Length == 0 ? "(none)" : joined;
    }

    private static async Task<int> RunScanAsync(CliOptions options, CliOutput output)
    {
        var profile = await OsDetector.GetProfileAsync();
        WriteHeader(output, "scan", profile);

        bool canUseRoot = TryAuthenticateForScan(options, output);

        output.Human($"Privileges: {PrivilegeLabel(canUseRoot, options)}");
        PrintFilters(output, options);
        output.Human();

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;

        try
        {
            var items = await CleanupScanner.ScanAsync(
                profile, canUseRoot, new CliProgress(output), cts.Token);

            var selection = CliOptions.Select(items, options);
            var hidden = CliOptions.DescribeHidden(items, options);

            if (options.Json)
            {
                WriteJson(output, CliReport.CreateScan(
                    profile, canUseRoot, options, items.Count, selection, hidden));
                return ExitSuccess;
            }

            WriteScanResults(output, options, items, selection, hidden);
            return ExitSuccess;
        }
        catch (OperationCanceledException)
        {
            output.Info("Scan cancelled.");
            return ExitInterrupted;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            Credenciales.Clear();
        }
    }

    private static async Task<int> RunCleanAsync(CliOptions options, CliOutput output)
    {
        var profile = await OsDetector.GetProfileAsync();
        WriteHeader(output, "clean", profile);

        bool canUseRoot;

        if (options.NoSudo)
        {
            canUseRoot = false;
        }
        else if (!EnsureSudoAccess(output))
        {
            return ExitFailure;
        }
        else if (!AuthenticateAdmin(output))
        {
            output.Error("Administrator authentication failed; nothing was changed.");
            return ExitFailure;
        }
        else
        {
            canUseRoot = true;
        }

        output.Human($"Privileges: {PrivilegeLabel(canUseRoot, options)}");
        PrintFilters(output, options);
        output.Human();

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;

        try
        {
            var scanned = await CleanupScanner.ScanAsync(
                profile, canUseRoot, new CliProgress(output), cts.Token);

            var selection = CliOptions.Select(scanned, options);

            if (selection.Selected.Count == 0)
            {
                output.Info("No items match the selection; nothing to clean.");

                if (options.Json)
                {
                    WriteJson(output, CliReport.CreateClean(
                        profile, canUseRoot, options, scanned.Count, selection,
                        confirmed: false, executed: Array.Empty<CliExecutedItem>()));
                }

                return ExitSuccess;
            }

            var lockStatuses = await PackageManagerLock.CheckForItemsAsync(
                selection.Selected, cts.Token);

            WriteCleanPlan(output, options, scanned.Count, selection, lockStatuses);

            if (options.DryRun)
            {
                if (options.Json)
                {
                    WriteJson(output, CliReport.CreateClean(
                        profile, canUseRoot, options, scanned.Count, selection,
                        confirmed: false, executed: Array.Empty<CliExecutedItem>()));
                }
                else
                {
                    output.Result("Dry run: nothing was changed.");
                }

                return ExitSuccess;
            }

            if (!ConfirmCleanup(options, output))
            {
                output.Info("Cleanup cancelled; nothing was changed.");

                if (options.Json)
                {
                    WriteJson(output, CliReport.CreateClean(
                        profile, canUseRoot, options, scanned.Count, selection,
                        confirmed: false, executed: Array.Empty<CliExecutedItem>()));
                }

                return ExitCancelled;
            }

            var executed = new List<CliExecutedItem>();

            foreach (var item in selection.Selected)
            {
                cts.Token.ThrowIfCancellationRequested();

                var result = await CleanupExecutor.ExecuteAsync(
                    item, new CliProgress(output), cts.Token);

                executed.Add(new CliExecutedItem(item, result));
            }

            if (options.Json)
            {
                WriteJson(output, CliReport.CreateClean(
                    profile, canUseRoot, options, scanned.Count, selection,
                    confirmed: true, executed));
            }
            else
            {
                WriteCleanSummary(output, executed);
            }

            return executed.Any(item => !item.Result.Success && !item.Result.Skipped)
                ? ExitFailure
                : ExitSuccess;
        }
        catch (OperationCanceledException)
        {
            output.Info("Cleanup cancelled.");
            return ExitInterrupted;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            Credenciales.Clear();
        }
    }

    private static bool TryAuthenticateForScan(CliOptions options, CliOutput output)
    {
        if (options.NoSudo)
        {
            output.Human("Skipping sudo (--no-sudo).");
            return false;
        }

        if (!SudoEnvironment.CurrentUserHasSudo())
        {
            output.Human("Scanning user paths only: no sudo access.");
            return false;
        }

        if (Console.IsInputRedirected)
        {
            output.Human("Scanning user paths only: no terminal for sudo.");
            return false;
        }

        output.Human(
            "Administrator access lets the scan measure system caches and logs.");

        bool authenticated = AuthenticateAdmin(output);
        if (!authenticated)
        {
            output.Human("Continuing with user paths only.");
        }

        return authenticated;
    }

    private static bool EnsureSudoAccess(CliOutput output)
    {
        if (SudoEnvironment.CurrentUserHasSudo())
        {
            if (Console.IsInputRedirected)
            {
                output.Error(
                    "sudo needs a terminal for the password. " +
                    "Pass --no-sudo to clean user paths only.");
                return false;
            }

            return true;
        }

        output.Error(
            "Administrator (sudo) privileges are required, but the current " +
            "user cannot run sudo.");
        output.Error("CLEAN-Util needs root to clean system paths. Add your user to the sudo group:");
        output.Error("  Debian/Ubuntu/Mint:   sudo usermod -aG sudo <your-user>");
        output.Error("  Fedora/RHEL/CentOS:   sudo usermod -aG wheel <your-user>");
        output.Error("  Arch/Manjaro/CachyOS: sudo usermod -aG wheel <your-user>");
        output.Error("  openSUSE:             sudo usermod -aG wheel <your-user>");
        output.Error("Then log out and back in for the change to take effect.");
        output.Error("Or pass --no-sudo to clean user paths only.");
        return false;
    }

    private static bool AuthenticateAdmin(CliOutput output)
    {
        const int maxAttempts = 3;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            output.Prompt("Enter administrator password for sudo (ENTER to cancel): ");
            Credenciales.AdminPassword = ReadPassword();

            if (string.IsNullOrWhiteSpace(Credenciales.AdminPassword))
            {
                Credenciales.Clear();
                output.Info("No password entered; no privileged commands were run.");
                return false;
            }

            var result = ShellHelper.EjecutarComoRoot("true");
            if (result.ExitCode == ShellHelper.ExitOk)
            {
                return true;
            }

            Credenciales.Clear();

            if (result.ExitCode == ShellHelper.ExitPasswordIncorrect)
            {
                output.Error($"Incorrect password ({attempt} of {maxAttempts}).");
            }
            else
            {
                output.Error($"Could not authenticate with sudo: {result.Stderr}");
                return false;
            }
        }

        return false;
    }

    private static bool ConfirmCleanup(CliOptions options, CliOutput output)
    {
        if (options.AssumeYes)
        {
            output.Info("Confirmation skipped with --yes.");
            return true;
        }

        if (Console.IsInputRedirected)
        {
            if (Environment.GetEnvironmentVariable("CLEAN_UTIL_CONFIRM") == "1")
            {
                return true;
            }

            output.Error(
                "stdin is not a terminal; pass --yes or set " +
                "CLEAN_UTIL_CONFIRM=1 to confirm.");
            return false;
        }

        output.Prompt("Type 'yes' to run the real cleanup: ");
        return string.Equals(
            Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
    }

    // Hidden password input.
    private static string ReadPassword()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? "";
        }

        var password = "";

        while (true)
        {
            var key = Console.ReadKey(true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace && password.Length > 0)
            {
                password = password[..^1];
                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                password += key.KeyChar;
            }
        }

        Console.WriteLine();
        return password;
    }

    private static async Task<int> RunDoctorAsync(CliOptions options)
    {
        var output = new CliOutput(options);
        try
        {
            var snapshot = await DoctorReport.CollectAsync();
            if (options.Json)
            {
                output.Result(DoctorReport.ToJson(snapshot));
            }
            else
            {
                output.Result(DoctorReport.ToText(snapshot));
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            output.Error($"doctor failed: {ex.Message}");
            return ExitFailure;
        }
    }

    /// <summary>
    /// Read-only audit of what actually occupies the system disk. It exists so
    /// the tool stays useful when no cleanup candidate is available: the user
    /// can see the large directories and files and decide what to move or delete.
    /// </summary>
    private static async Task<int> RunUsageAsync(CliOptions options)
    {
        var output = new CliOutput(options);
        var profile = await OsDetector.GetProfileAsync();
        WriteHeader(output, "usage", profile);

        bool canUseRoot = TryAuthenticateForScan(options, output);
        output.Human($"Privileges: {PrivilegeLabel(canUseRoot, options)}");
        output.Human();

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;

        try
        {
            var progress = new CliProgress(output);
            var audit = await DiskUsageAudit.ScanAsync(
                canUseRoot,
                options.Limit ?? DiskUsageAudit.DefaultTop,
                options.MinBytes > 0 ? options.MinBytes : DiskUsageAudit.DefaultMinBytes,
                progress,
                cts.Token);

            var files = (await LargeFileScanner.ScanAsync(canUseRoot, progress, cts.Token))
                .Take(10)
                .Select(file => new DiskUsageEntry(file.FullPath, file.SizeBytes))
                .ToList();

            var disk = DiskUsageProbe.Read();

            if (options.Json)
            {
                output.Result(JsonSerializer.Serialize(
                    new DiskUsageReport(
                        SchemaVersion: 1,
                        GeneratedAtUtc: DateTimeOffset.UtcNow.ToString("o"),
                        DiskTotalBytes: disk.TotalBytes,
                        DiskFreeBytes: disk.FreeBytes,
                        Roots: audit.Roots,
                        Directories: audit.Directories,
                        LargestFiles: files,
                        Warnings: audit.Warnings),
                    JsonOptions));
            }
            else
            {
                PrintUsageReport(output, disk, audit, files);
            }

            return ExitSuccess;
        }
        catch (OperationCanceledException)
        {
            output.Info("Disk usage audit cancelled.");
            return ExitInterrupted;
        }
        catch (Exception ex)
        {
            output.Error($"usage failed: {ex.Message}");
            return ExitFailure;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            Credenciales.Clear();
        }
    }

    private static void PrintUsageReport(
        CliOutput output,
        DiskUsage disk,
        DiskUsageAuditResult audit,
        IReadOnlyList<DiskUsageEntry> files)
    {
        output.Human("System disk");
        output.Human(
            $"  {(disk.IsAvailable ? $"{ByteFormatter.Format(disk.TotalBytes - disk.FreeBytes)} used / " +
                $"{ByteFormatter.Format(disk.FreeBytes)} free / {ByteFormatter.Format(disk.TotalBytes)} total" : "unavailable")}");
        output.Human($"  Local mounts measured: {string.Join(", ", audit.Roots)}");
        output.Human();

        output.Human("Largest directories");
        if (audit.Directories.Count == 0)
        {
            output.Human("  (none above the current minimum size)");
        }
        else
        {
            foreach (var entry in audit.Directories)
            {
                output.Human($"  {ByteFormatter.Format(entry.Bytes).PadLeft(12)}  {entry.Path}");
            }
        }

        output.Human();
        output.Human("Largest files (>= 1 GB)");
        if (files.Count == 0)
        {
            output.Human("  (none)");
        }
        else
        {
            foreach (var file in files)
            {
                output.Human($"  {ByteFormatter.Format(file.Bytes).PadLeft(12)}  {file.Path}");
            }
        }

        if (audit.Warnings.Count > 0)
        {
            output.Human();
            output.Human("Notes");
            foreach (var warning in audit.Warnings.Distinct(StringComparer.Ordinal))
            {
                output.Human($"  - {warning}");
            }
        }

        output.Human();
        output.Human("Read-only: nothing was changed.");
    }

    private static void WriteHeader(
        CliOutput output,
        string command,
        SystemProfile profile)
    {
        output.Human($"CLEAN-Util {GetVersion()} · {command}");
        output.Human(
            $"System: {profile.PrettyName} · {PackageManagerLabel(profile)} · " +
            $"{profile.FilesystemDetail}");
    }

    private static void PrintFilters(CliOutput output, CliOptions options)
    {
        var filters = new List<string>();

        if (options.RisksExplicit || options.Command == CliCommand.Clean)
        {
            filters.Add(
                "risk=" + string.Join(
                    ",",
                    options.Risks
                        .OrderBy(risk => risk)
                        .Select(CliReport.RiskName)));
        }

        if (options.MinBytes > 0)
        {
            filters.Add($"min-size={ByteFormatter.Format(options.MinBytes)}");
        }

        if (options.Categories.Count > 0)
        {
            filters.Add("category=" + string.Join(",", options.Categories));
        }

        if (options.Ids.Count > 0)
        {
            filters.Add("id=" + string.Join(",", options.Ids));
        }

        if (options.Excludes.Count > 0)
        {
            filters.Add("exclude=" + string.Join(",", options.Excludes));
        }

        if (options.Limit is int limit)
        {
            filters.Add($"limit={limit}");
        }

        if (filters.Count > 0)
        {
            output.Human("Filters: " + string.Join(" · ", filters));
        }
    }

    private static void WriteScanResults(
        CliOutput output,
        CliOptions options,
        IReadOnlyList<ScanItem> items,
        CliSelection selection,
        CliHiddenSummary hidden)
    {
        if (items.Count == 0)
        {
            output.Result("No cleanup candidates were found.");
            PrintHiddenSummary(output, hidden);
            output.Result("Run 'CLEAN-Util usage' to see where disk space is used.");
            return;
        }

        if (selection.Selected.Count == 0)
        {
            output.Result(
                $"No candidate matched the current filters ({items.Count} scanned).");
            PrintHiddenSummary(output, hidden);
            output.Result("Run 'CLEAN-Util usage' to see where disk space is used.");
            return;
        }

        bool detailed = options.Verbose || options.DryRun;

        foreach (var item in selection.Selected)
        {
            WriteScanItem(output, item, detailed);
            output.Result();
        }

        WriteRiskBreakdown(output, selection.Selected);

        string shown = options.Limit is int limit
            ? $"showing {selection.Selected.Count} of {selection.Matched.Count} " +
              $"matched (limit {limit})"
            : $"showing {selection.Matched.Count} matched";

        output.Result($"Scanned {items.Count} candidate(s); {shown}.");
        output.Result(
            $"Recoverable: {ByteFormatter.Format(selection.Selected.Sum(item => item.EstimatedBytes))}.");
        PrintHiddenSummary(output, hidden);
        output.Result(options.DryRun
            ? "Dry run: nothing was changed."
            : "Scan is read-only: nothing was changed.");
    }

    private static void PrintHiddenSummary(CliOutput output, CliHiddenSummary hidden)
    {
        if (hidden.TotalCount == 0)
        {
            return;
        }

        var reasons = new List<string>();
        if (hidden.ExcludedCount > 0)
        {
            reasons.Add(
                $"{hidden.ExcludedCount} hidden by saved exclusions " +
                $"({ByteFormatter.Format(hidden.ExcludedBytes)})");
        }

        if (hidden.RiskCount > 0)
        {
            reasons.Add(
                $"{hidden.RiskCount} above the selected risk level " +
                $"({ByteFormatter.Format(hidden.RiskBytes)})");
        }

        if (hidden.OtherFilterCount > 0)
        {
            reasons.Add(
                $"{hidden.OtherFilterCount} excluded by other filters " +
                $"({ByteFormatter.Format(hidden.OtherFilterBytes)})");
        }

        output.Result("Hidden candidates: " + string.Join("; ", reasons) + ".");
        output.Result(
            "Run 'CLEAN-Util scan --no-config --risk all' to see all candidates, " +
            "or 'CLEAN-Util usage' to see what occupies the disk.");
    }

    private static void WriteScanItem(
        CliOutput output,
        ScanItem item,
        bool detailed)
    {
        output.Result(
            $"{output.RiskCell(item.Risk)}  " +
            $"{ByteFormatter.Format(item.EstimatedBytes),10}  {item.Id}");
        output.Result($"  {item.Category} · {item.TargetPathOrCommand}");
        output.Result($"  {item.Details}");

        if (!string.IsNullOrWhiteSpace(item.Status))
        {
            output.Result($"  {item.Status}");
        }

        if (detailed)
        {
            WriteAction(item.Action, "  ", output.Result);
        }
    }

    private static void WriteCleanPlan(
        CliOutput output,
        CliOptions options,
        int candidates,
        CliSelection selection,
        IReadOnlyDictionary<string, PackageManagerLockStatus>? lockStatuses = null)
    {
        long total = selection.Selected.Sum(item => item.EstimatedBytes);

        output.Plan(
            $"Selection: {selection.Selected.Count} of {candidates} candidate(s) · " +
            $"estimated {ByteFormatter.Format(total)}");
        output.Plan(
            "Risk: " + string.Join(
                ", ",
                options.Risks
                    .OrderBy(risk => risk)
                    .Select(CliReport.RiskName)));

        if (lockStatuses is not null)
        {
            foreach (var status in lockStatuses.Values
                         .Where(status => status.State != PackageManagerLockState.Free))
            {
                output.Plan(status.IsBusy
                    ? $"Package manager: {status.Reason} " +
                      "The cache will be skipped if it is still busy."
                    : $"Package manager: {status.Reason} " +
                      "The cache will run with a warning if the lock cannot be verified.");
            }
        }

        output.Plan();

        int index = 1;
        foreach (var item in selection.Selected)
        {
            output.Plan(
                $"[{index}/{selection.Selected.Count}] {output.RiskCell(item.Risk)}  " +
                $"{ByteFormatter.Format(item.EstimatedBytes),10}  {item.Id}");
            output.Plan($"  {item.Category} · {item.TargetPathOrCommand}");
            output.Plan($"  {item.Details}");

            if (!string.IsNullOrWhiteSpace(item.Status))
            {
                output.Plan($"  {item.Status}");
            }

            WriteAction(item.Action, "  ", output.Plan);
            output.Plan();
            index++;
        }

        output.Plan($"Estimated recoverable space: {ByteFormatter.Format(total)}.");
    }

    private static void WriteCleanSummary(
        CliOutput output,
        IReadOnlyList<CliExecutedItem> executed)
    {
        output.Result();

        var skippedItems = executed
            .Where(item => item.Result.Skipped)
            .ToList();

        var failedItems = executed
            .Where(item => !item.Result.Success && !item.Result.Skipped)
            .ToList();

        foreach (var item in skippedItems)
        {
            output.Result($"[SKIP] {item.Item.Id}: {item.Result.Message}");
        }

        foreach (var item in failedItems)
        {
            output.Result($"[FAIL] {item.Item.Id}: {item.Result.Message}");
        }

        if (skippedItems.Count + failedItems.Count > 0)
        {
            output.Result();
        }

        int succeeded = executed.Count(item => item.Result.Success && !item.Result.Skipped);
        int skipped = skippedItems.Count;
        int failed = failedItems.Count;
        long freed = executed.Sum(item => item.Result.FreedBytes);

        string details = string.Empty;
        if (skipped > 0)
        {
            details += $"; {skipped} skipped";
        }

        if (failed > 0)
        {
            details += $"; {failed} failed";
        }

        output.Result(
            $"Cleanup finished: {succeeded} of {executed.Count} succeeded" +
            $"{details}; {ByteFormatter.Format(freed)} actually freed.");
    }

    private static void WriteRiskBreakdown(
        CliOutput output,
        IReadOnlyList<ScanItem> items)
    {
        output.Result();

        foreach (var group in items
                     .GroupBy(item => item.Risk)
                     .OrderBy(group => group.Key))
        {
            output.Result(
                $"  {output.RiskCell(group.Key)}  " +
                $"{group.Count(),3} item(s)  " +
                $"{ByteFormatter.Format(group.Sum(item => item.EstimatedBytes)),10}");
        }

        output.Result();
    }

    private static void WriteAction(
        CleanupAction action,
        string indent,
        Action<string> write)
    {
        write($"{indent}action: {action.Description}");

        foreach (string command in action.Commands)
        {
            write($"{indent}run:    {ShellHelper.RedactSecrets(command)}");
        }

        foreach (string path in action.PreviewPaths)
        {
            write($"{indent}path:   {path}");
        }
    }

    private static string PrivilegeLabel(
        bool canUseRoot,
        CliOptions options)
    {
        if (canUseRoot)
        {
            return "administrator (sudo)";
        }

        return options.NoSudo
            ? "user paths only (--no-sudo)"
            : "user paths only";
    }

    private static string PackageManagerLabel(SystemProfile profile) =>
        profile.HasPackageManager
            ? PackageManagerCatalog.GetDisplayName(profile.PackageManager)
            : "none";

    private static string GetVersion()
    {
        var assembly = typeof(CliApp).Assembly;
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    }

    private static void WriteJson(CliOutput output, CliReportData report)
    {
        output.Result(JsonSerializer.Serialize(report, JsonOptions));
    }

    /// <summary>Synchronous progress sink so the CLI output keeps its order.</summary>
    private sealed class CliProgress : IProgress<string>
    {
        private readonly CliOutput _output;

        public CliProgress(CliOutput output)
        {
            _output = output;
        }

        public void Report(string value) => _output.Info(value);
    }

    /// <summary>
    /// Keeps human output, JSON output and diagnostics separate. In JSON mode
    /// only the final document goes to stdout; progress and prompts go to
    /// stderr so the output stays parseable.
    /// </summary>
    private sealed class CliOutput
    {
        private readonly bool _json;
        private readonly bool _quiet;
        private readonly bool _color;

        public CliOutput(CliOptions options)
        {
            _json = options.Json;
            _quiet = options.Quiet;
            _color = !options.Json &&
                     !options.NoColor &&
                     !Console.IsOutputRedirected &&
                     Environment.GetEnvironmentVariable("NO_COLOR") is null;
        }

        private TextWriter Diagnostics => _json ? Console.Error : Console.Out;

        /// <summary>Header or informational text; omitted in JSON and quiet modes.</summary>
        public void Human(string message = "")
        {
            if (!_json && !_quiet)
            {
                Console.Out.WriteLine(message);
            }
        }

        /// <summary>Progress text; suppressed with --quiet.</summary>
        public void Info(string message)
        {
            if (!_quiet)
            {
                Diagnostics.WriteLine(message);
            }
        }

        /// <summary>Destructive plan; always shown, but on stderr in JSON mode.</summary>
        public void Plan(string message = "")
        {
            Diagnostics.WriteLine(message);
        }

        public void Prompt(string message)
        {
            Diagnostics.Write(message);
        }

        public void Error(string message)
        {
            Console.Error.WriteLine($"error: {message}");
        }

        public void Result(string message = "")
        {
            Console.Out.WriteLine(message);
        }

        public string RiskCell(RiskLevel risk)
        {
            string label = risk switch
            {
                RiskLevel.Safe => "Safe",
                RiskLevel.Moderate => "Moderate",
                _ => "Advanced"
            };

            string padded = label.PadRight(9);

            if (!_color)
            {
                return padded;
            }

            string color = risk switch
            {
                RiskLevel.Safe => "\u001b[32m",
                RiskLevel.Moderate => "\u001b[33m",
                _ => "\u001b[31m"
            };

            return $"{color}{padded}\u001b[0m";
        }
    }
}
