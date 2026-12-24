using System;
using System.Collections.Generic;
using System.Linq;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>Command selected on the command line.</summary>
public enum CliCommand
{
    Help,
    Version,
    Scan,
    Clean,
    Config,
    Doctor,
    Usage
}

/// <summary>Parsed command-line options. Parsing is pure so it can be tested.</summary>
public sealed record CliOptions
{
    public static readonly IReadOnlySet<RiskLevel> AllRisks =
        new HashSet<RiskLevel> { RiskLevel.Safe, RiskLevel.Moderate, RiskLevel.Advanced };

    public static readonly IReadOnlySet<RiskLevel> SafeRisk =
        new HashSet<RiskLevel> { RiskLevel.Safe };

    /// <summary>Risks up to and including <paramref name="maximum"/>.</summary>
    public static IReadOnlySet<RiskLevel> RisksUpTo(RiskLevel maximum) =>
        AllRisks.Where(risk => risk <= maximum).ToHashSet();

    public CliCommand Command { get; init; } = CliCommand.Help;

    /// <summary>Command whose help should be printed; null means the general help.</summary>
    public CliCommand? HelpTopic { get; init; }

    /// <summary>Whether --help was requested for the selected command.</summary>
    public bool ShowHelp { get; init; }

    /// <summary>For scan, show the captured action. For clean, do not execute it.</summary>
    public bool DryRun { get; init; }

    public bool Json { get; init; }

    public bool Quiet { get; init; }

    public bool NoColor { get; init; }

    public bool Verbose { get; init; }

    public bool AssumeYes { get; init; }

    public bool NoSudo { get; init; }

    /// <summary>Ignore the per-user settings file for reproducible runs.</summary>
    public bool NoConfig { get; init; }

    /// <summary>Persistent settings loaded by the CLI, or defaults for --no-config.</summary>
    public CleanUtilSettings Settings { get; init; } = new();

    /// <summary>ID patterns added to the persistent exclusions by `config`.</summary>
    public IReadOnlyList<string> AddExcludedIds { get; init; } = Array.Empty<string>();

    /// <summary>Category substrings added to the persistent exclusions by `config`.</summary>
    public IReadOnlyList<string> AddExcludedCategories { get; init; } = Array.Empty<string>();

    /// <summary>Whether `config` should change the stored default risk.</summary>
    public bool DefaultRiskSpecified { get; init; }

    /// <summary>New default risk; null means "use the tool defaults".</summary>
    public RiskLevel? DefaultRisk { get; init; }

    /// <summary>Whether `config` should change the stored large-file threshold.</summary>
    public bool LargeFileThresholdSpecified { get; init; }

    public long LargeFileThresholdBytes { get; init; }

    /// <summary>Discard all stored settings before printing the new state.</summary>
    public bool ResetSettings { get; init; }

    public bool RisksExplicit { get; init; }

    public IReadOnlySet<RiskLevel> Risks { get; init; } = AllRisks;

    public IReadOnlyList<string> Categories { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Ids { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Excludes { get; init; } = Array.Empty<string>();

    public long MinBytes { get; init; }

    public int? Limit { get; init; }

    /// <summary>
    /// Parses the arguments. It never touches the system, so callers can test
    /// invalid combinations without reaching sudo or the scanner.
    /// </summary>
    public static CliParseResult Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return CliParseResult.Ok(new CliOptions
            {
                Command = CliCommand.Help,
                HelpTopic = null
            });
        }

        CliCommand? command = null;
        CliCommand? helpTopic = null;
        bool showHelp = false;
        bool showVersion = false;
        bool dryRun = false;
        bool json = false;
        bool quiet = false;
        bool noColor = false;
        bool verbose = false;
        bool assumeYes = false;
        bool noSudo = false;
        bool noConfig = false;
        bool risksExplicit = false;
        var risks = new HashSet<RiskLevel>();
        var categories = new List<string>();
        var ids = new List<string>();
        var excludes = new List<string>();
        var addExcludedIds = new List<string>();
        var addExcludedCategories = new List<string>();
        bool defaultRiskSpecified = false;
        RiskLevel? defaultRisk = null;
        bool largeFileThresholdSpecified = false;
        long largeFileThresholdBytes = 0;
        bool resetSettings = false;
        long minBytes = 0;
        int? limit = null;

        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];

            if (argument == "--")
            {
                for (index++; index < args.Count; index++)
                {
                    if (!TrySetCommand(
                            args[index], ref command, out string? positionalError))
                    {
                        return CliParseResult.Invalid(positionalError!);
                    }
                }

                break;
            }

            if (!argument.StartsWith("-", StringComparison.Ordinal) || argument == "-")
            {
                switch (argument.ToLowerInvariant())
                {
                    case "scan":
                        if (!TrySetCommand(
                                CliCommand.Scan, ref command, out string? scanError))
                        {
                            return CliParseResult.Invalid(scanError!);
                        }

                        break;

                    case "clean":
                        if (!TrySetCommand(
                                CliCommand.Clean, ref command, out string? cleanError))
                        {
                            return CliParseResult.Invalid(cleanError!);
                        }

                        break;

                    case "help":
                        showHelp = true;
                        if (index + 1 < args.Count &&
                            !args[index + 1].StartsWith("-", StringComparison.Ordinal))
                        {
                            if (!TryParseHelpTopic(
                                    args[++index], out helpTopic, out string? topicError))
                            {
                                return CliParseResult.Invalid(topicError!);
                            }
                        }

                        break;

                    case "config":
                        if (!TrySetCommand(
                                CliCommand.Config, ref command, out string? configError))
                        {
                            return CliParseResult.Invalid(configError!);
                        }

                        break;

                    case "doctor":
                    case "diagnostics":
                        if (!TrySetCommand(
                                CliCommand.Doctor, ref command, out string? doctorError))
                        {
                            return CliParseResult.Invalid(doctorError!);
                        }

                        break;

                    case "usage":
                    case "disk-usage":
                        if (!TrySetCommand(
                                CliCommand.Usage, ref command, out string? usageError))
                        {
                            return CliParseResult.Invalid(usageError!);
                        }

                        break;

                    case "version":
                        showVersion = true;
                        break;

                    default:
                        return CliParseResult.Invalid($"Unknown command: {argument}");
                }

                continue;
            }

            string name = argument;
            string? inlineValue = null;
            int equals = argument.IndexOf('=');
            if (equals > 0)
            {
                name = argument[..equals];
                inlineValue = argument[(equals + 1)..];
            }

            switch (name)
            {
                case "-h":
                case "--help":
                    showHelp = true;
                    break;

                case "-v":
                case "--version":
                    showVersion = true;
                    break;

                case "-j":
                case "--json":
                    json = true;
                    break;

                case "-q":
                case "--quiet":
                    quiet = true;
                    break;

                case "--no-color":
                    noColor = true;
                    break;

                case "--verbose":
                    verbose = true;
                    break;

                case "-y":
                case "--yes":
                    assumeYes = true;
                    break;

                case "--no-sudo":
                case "--user-only":
                    noSudo = true;
                    break;

                case "--no-config":
                    noConfig = true;
                    break;

                case "--exclude-id":
                case "--add-exclude-id":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!TryAppendList(value, addExcludedIds, out string? listError))
                    {
                        return CliParseResult.Invalid($"{name}: {listError}");
                    }

                    break;
                }

                case "--exclude-category":
                case "--add-exclude-category":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!TryAppendList(value, addExcludedCategories, out string? listError))
                    {
                        return CliParseResult.Invalid($"{name}: {listError}");
                    }

                    break;
                }

                case "--default-risk":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (string.Equals(value, "all", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
                    {
                        defaultRisk = null;
                    }
                    else if (Enum.TryParse(value, ignoreCase: true, out RiskLevel parsedRisk) &&
                             Enum.IsDefined(parsedRisk))
                    {
                        defaultRisk = parsedRisk;
                    }
                    else
                    {
                        return CliParseResult.Invalid(
                            $"Unknown default risk: '{value}'. Use safe, moderate, advanced or all.");
                    }

                    defaultRiskSpecified = true;
                    break;
                }

                case "--large-file-threshold":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!HumanSize.TryParse(value, out long parsedBytes) || parsedBytes <= 0)
                    {
                        return CliParseResult.Invalid(
                            $"Invalid size for --large-file-threshold: '{value}'. " +
                            "Use for example 5GB.");
                    }

                    largeFileThresholdBytes = parsedBytes;
                    largeFileThresholdSpecified = true;
                    break;
                }

                case "--reset":
                    resetSettings = true;
                    break;

                case "-n":
                case "--dry-run":
                    dryRun = true;
                    break;

                case "--scan":
                    if (!TrySetCommand(
                            CliCommand.Scan, ref command, out string? legacyScanError))
                    {
                        return CliParseResult.Invalid(legacyScanError!);
                    }

                    break;

                case "--clean-safe":
                    if (!TrySetCommand(
                            CliCommand.Clean, ref command, out string? legacyCleanError))
                    {
                        return CliParseResult.Invalid(legacyCleanError!);
                    }

                    break;

                case "--all":
                    risks.Clear();
                    risks.UnionWith(AllRisks);
                    risksExplicit = true;
                    break;

                case "--safe":
                    risks.Clear();
                    risks.Add(RiskLevel.Safe);
                    risksExplicit = true;
                    break;

                case "--risk":
                case "-r":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!TryParseRisks(value, out var parsedRisks, out string? riskError))
                    {
                        return CliParseResult.Invalid(riskError!);
                    }

                    risks.UnionWith(parsedRisks);
                    risksExplicit = true;
                    break;
                }

                case "--id":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!TryAppendList(value, ids, out string? listError))
                    {
                        return CliParseResult.Invalid($"{name}: {listError}");
                    }

                    break;
                }

                case "--category":
                case "--categories":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!TryAppendList(value, categories, out string? listError))
                    {
                        return CliParseResult.Invalid($"{name}: {listError}");
                    }

                    break;
                }

                case "--exclude":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!TryAppendList(value, excludes, out string? listError))
                    {
                        return CliParseResult.Invalid($"{name}: {listError}");
                    }

                    break;
                }

                case "--min-size":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!HumanSize.TryParse(value, out long parsedBytes))
                    {
                        return CliParseResult.Invalid(
                            $"Invalid size for --min-size: '{value}'. Use for example 500MB or 2GiB.");
                    }

                    minBytes = parsedBytes;
                    break;
                }

                case "--limit":
                {
                    if (!TryTakeValue(
                            name, inlineValue, args, ref index,
                            out string value, out string? valueError))
                    {
                        return CliParseResult.Invalid(valueError!);
                    }

                    if (!int.TryParse(value, out int parsedLimit) || parsedLimit <= 0)
                    {
                        return CliParseResult.Invalid(
                            $"Invalid value for --limit: '{value}'. Use a positive integer.");
                    }

                    limit = parsedLimit;
                    break;
                }

                default:
                    return CliParseResult.Invalid($"Unknown option: {name}");
            }
        }

        if (showVersion)
        {
            return CliParseResult.Ok(new CliOptions
            {
                Command = CliCommand.Version,
                ShowHelp = showHelp,
                HelpTopic = helpTopic
            });
        }

        if (showHelp)
        {
            return CliParseResult.Ok(new CliOptions
            {
                Command = CliCommand.Help,
                HelpTopic = command is CliCommand.Scan or CliCommand.Clean or CliCommand.Config
                    or CliCommand.Doctor or CliCommand.Usage
                    ? command
                    : helpTopic,
                ShowHelp = true
            });
        }

        CliCommand finalCommand = command ?? CliCommand.Scan;

        if (assumeYes && finalCommand != CliCommand.Clean)
        {
            return CliParseResult.Invalid("Option --yes only applies to the clean command.");
        }

        bool editsSettings =
            addExcludedIds.Count > 0 ||
            addExcludedCategories.Count > 0 ||
            defaultRiskSpecified ||
            largeFileThresholdSpecified ||
            resetSettings;

        if (finalCommand != CliCommand.Config && editsSettings)
        {
            return CliParseResult.Invalid(
                "Options that change the saved settings only apply to the config command.");
        }

        if (finalCommand == CliCommand.Config && noConfig)
        {
            return CliParseResult.Invalid(
                "Option --no-config cannot be combined with the config command.");
        }

        bool filtersUsed =
            risksExplicit ||
            dryRun ||
            assumeYes ||
            noSudo ||
            categories.Count > 0 ||
            ids.Count > 0 ||
            excludes.Count > 0 ||
            minBytes > 0 ||
            limit is not null;
        if (finalCommand == CliCommand.Doctor && filtersUsed)
        {
            return CliParseResult.Invalid(
                "The doctor command does not support scan/clean filters. " +
                "Use 'CLEAN-Util doctor [--json]' to print diagnostics.");
        }

        if (finalCommand == CliCommand.Usage && (
                risksExplicit || dryRun || assumeYes || noConfig ||
                categories.Count > 0 || ids.Count > 0 || excludes.Count > 0))
        {
            return CliParseResult.Invalid(
                "The usage command only supports --limit, --min-size, --json, " +
                "--quiet, --no-color and --no-sudo.");
        }

        IReadOnlySet<RiskLevel> finalRisks;
        if (risksExplicit)
        {
            finalRisks = risks;
        }
        else
        {
            finalRisks = finalCommand == CliCommand.Clean ? SafeRisk : AllRisks;
        }

        return CliParseResult.Ok(new CliOptions
        {
            Command = finalCommand,
            DryRun = dryRun,
            Json = json,
            Quiet = quiet,
            NoColor = noColor,
            Verbose = verbose,
            AssumeYes = assumeYes,
            NoSudo = noSudo,
            NoConfig = noConfig,
            AddExcludedIds = addExcludedIds,
            AddExcludedCategories = addExcludedCategories,
            DefaultRiskSpecified = defaultRiskSpecified,
            DefaultRisk = defaultRisk,
            LargeFileThresholdSpecified = largeFileThresholdSpecified,
            LargeFileThresholdBytes = largeFileThresholdBytes,
            ResetSettings = resetSettings,
            RisksExplicit = risksExplicit,
            Risks = finalRisks,
            Categories = categories,
            Ids = ids,
            Excludes = excludes,
            MinBytes = minBytes,
            Limit = limit
        });
    }

    /// <summary>
    /// Applies the filters and returns both the matched items and the subset
    /// kept after --limit. Matched is useful for summaries; Selected is what
    /// the CLI displays or cleans.
    /// </summary>
    public static CliSelection Select(
        IEnumerable<ScanItem> items,
        CliOptions options)
    {
        var matched = items
            .Where(item => Matches(item, options))
            .OrderByDescending(item => item.EstimatedBytes)
            .ThenBy(item => item.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToList();

        IReadOnlyList<ScanItem> selected = options.Limit is int limit
            ? matched.Take(limit).ToList()
            : matched;

        return new CliSelection(matched, selected);
    }

    /// <summary>
    /// Explains why candidates were not shown: saved exclusions, risk limit and
    /// other filters. Without this, a scan with no matching items looks like an
    /// empty disk even when gigabytes are hidden by preferences.
    /// </summary>
    public static CliHiddenSummary DescribeHidden(
        IEnumerable<ScanItem> items,
        CliOptions options)
    {
        int exclusionCount = 0;
        long exclusionBytes = 0;
        int riskCount = 0;
        long riskBytes = 0;
        int filterCount = 0;
        long filterBytes = 0;

        foreach (var item in items)
        {
            if (Matches(item, options))
            {
                continue;
            }

            if (SettingsStore.IsExcluded(options.Settings, item))
            {
                exclusionCount++;
                exclusionBytes += item.EstimatedBytes;
            }
            else if (!options.Risks.Contains(item.Risk))
            {
                riskCount++;
                riskBytes += item.EstimatedBytes;
            }
            else
            {
                filterCount++;
                filterBytes += item.EstimatedBytes;
            }
        }

        return new CliHiddenSummary(
            exclusionCount, exclusionBytes,
            riskCount, riskBytes,
            filterCount, filterBytes);
    }

    public static bool Matches(ScanItem item, CliOptions options)
    {
        if (!options.Risks.Contains(item.Risk) ||
            item.EstimatedBytes < options.MinBytes)
        {
            return false;
        }

        // Saved exclusions apply to scans and cleans. --exclude adds to them
        // for the current invocation only.
        if (SettingsStore.IsExcluded(options.Settings, item))
        {
            return false;
        }

        if (options.Categories.Count > 0 &&
            !options.Categories.Any(filter =>
                item.Category.Contains(filter, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (options.Ids.Count > 0 &&
            !options.Ids.Any(pattern => IdMatches(item.Id, pattern)))
        {
            return false;
        }

        if (options.Excludes.Any(pattern =>
                IdMatches(item.Id, pattern) ||
                item.Category.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Matches an exact ID, an ID prefix (so long container IDs can be typed
    /// partially) or a pattern with '*' wildcards.
    /// </summary>
    public static bool IdMatches(string id, string pattern)
    {
        string value = pattern.Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (value.Contains('*'))
        {
            return WildcardMatches(value, id);
        }

        return id.Equals(value, StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(value, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool WildcardMatches(string pattern, string value)
    {
        int patternIndex = 0;
        int valueIndex = 0;
        int starIndex = -1;
        int starValueIndex = 0;

        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length &&
                char.ToLowerInvariant(pattern[patternIndex]) ==
                char.ToLowerInvariant(value[valueIndex]))
            {
                patternIndex++;
                valueIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                starValueIndex = valueIndex;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                valueIndex = ++starValueIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private static bool TrySetCommand(
        string value,
        ref CliCommand? command,
        out string? error)
    {
        if (!Enum.TryParse(value, ignoreCase: true, out CliCommand parsed) ||
            !Enum.IsDefined(parsed) ||
            parsed is CliCommand.Help or CliCommand.Version)
        {
            command = null;
            error = $"Unknown command: {value}";
            return false;
        }

        return TrySetCommand(parsed, ref command, out error);
    }

    private static bool TrySetCommand(
        CliCommand value,
        ref CliCommand? command,
        out string? error)
    {
        if (command is { } existing && existing != value)
        {
            error =
                $"Conflicting commands: {existing.ToString().ToLowerInvariant()} and " +
                $"{value.ToString().ToLowerInvariant()}.";
            return false;
        }

        command = value;
        error = null;
        return true;
    }

    private static bool TryParseHelpTopic(
        string value,
        out CliCommand? topic,
        out string? error)
    {
        if (Enum.TryParse(value, ignoreCase: true, out CliCommand parsed) &&
            parsed is CliCommand.Scan or CliCommand.Clean or CliCommand.Config
                or CliCommand.Usage)
        {
            topic = parsed;
            error = null;
            return true;
        }

        topic = null;
        error = $"Unknown help topic: {value}";
        return false;
    }

    private static bool TryParseRisks(
        string value,
        out IReadOnlySet<RiskLevel> parsed,
        out string? error)
    {
        var result = new HashSet<RiskLevel>();

        foreach (string raw in value.Split(
                     ',', StringSplitOptions.RemoveEmptyEntries |
                          StringSplitOptions.TrimEntries))
        {
            if (string.Equals(raw, "all", StringComparison.OrdinalIgnoreCase))
            {
                result.UnionWith(AllRisks);
                continue;
            }

            if (!Enum.TryParse(raw, ignoreCase: true, out RiskLevel risk))
            {
                parsed = result;
                error =
                    $"Unknown risk level: '{raw}'. Use safe, moderate, advanced or all.";
                return false;
            }

            result.Add(risk);
        }

        if (result.Count == 0)
        {
            parsed = result;
            error = "Option --risk needs at least one level: safe, moderate, advanced or all.";
            return false;
        }

        parsed = result;
        error = null;
        return true;
    }

    private static bool TryAppendList(
        string value,
        List<string> target,
        out string? error)
    {
        var values = value.Split(
            ',', StringSplitOptions.RemoveEmptyEntries |
                 StringSplitOptions.TrimEntries);

        if (values.Length == 0)
        {
            error = "The value cannot be empty.";
            return false;
        }

        target.AddRange(values);
        error = null;
        return true;
    }

    private static bool TryTakeValue(
        string option,
        string? inlineValue,
        IReadOnlyList<string> args,
        ref int index,
        out string value,
        out string? error)
    {
        if (inlineValue is not null)
        {
            value = inlineValue;
            error = value.Length == 0 ? $"Option {option} requires a value." : null;
            return error is null;
        }

        if (index + 1 >= args.Count ||
            args[index + 1].StartsWith("-", StringComparison.Ordinal))
        {
            value = string.Empty;
            error = $"Option {option} requires a value.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }
}

/// <summary>Result of parsing the command line.</summary>
public sealed record CliParseResult(CliOptions? Options, string? Error)
{
    public bool Success => Options is not null;

    public static CliParseResult Ok(CliOptions options) => new(options, null);

    public static CliParseResult Invalid(string error) => new(null, error);
}

/// <summary>Items matched by the filters and the subset kept after --limit.</summary>
public sealed record CliSelection(
    IReadOnlyList<ScanItem> Matched,
    IReadOnlyList<ScanItem> Selected);

/// <summary>Counts and bytes of cleanup candidates hidden by each filter.</summary>
public sealed record CliHiddenSummary(
    int ExcludedCount,
    long ExcludedBytes,
    int RiskCount,
    long RiskBytes,
    int OtherFilterCount,
    long OtherFilterBytes)
{
    public int TotalCount => ExcludedCount + RiskCount + OtherFilterCount;

    public long TotalBytes => ExcludedBytes + RiskBytes + OtherFilterBytes;
}
