using System;

namespace CLEAN_Util.Models;

/// <summary>
/// Per-user preferences stored in
/// <c>$XDG_CONFIG_HOME/clean-util/settings.json</c>. Passwords, tokens and sudo
/// paths are never part of this schema.
/// </summary>
public sealed record CleanUtilSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>IDs (exact, prefix or '*' pattern) that must never be offered.</summary>
    public string[] ExcludedIds { get; init; } = [];

    /// <summary>Category substrings that must never be offered.</summary>
    public string[] ExcludedCategories { get; init; } = [];

    /// <summary>
    /// Maximum risk level selected by default. Null keeps the tool defaults
    /// (all risks for scan, safe only for clean).
    /// </summary>
    public RiskLevel? DefaultRisk { get; init; }

    /// <summary>Initial minimum size for the large-files tab.</summary>
    public long LargeFileThresholdBytes { get; init; } = 5L * 1024 * 1024 * 1024;
}
