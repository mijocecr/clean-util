using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;

namespace CLEAN_Util.Services;

/// <summary>A Snap revision discovered by `snap list --all`.</summary>
public sealed record SnapRevision(string Name, int Revision, string Version, string Notes)
{
    public bool IsDisabled => SnapService.IsDisabled(Notes);
}

/// <summary>
/// Read-only Snap discovery. Only disabled revisions are offered: the active
/// revision, the base snaps and every enabled package are left untouched.
/// Deleting a revision requires sudo, so the scanner only exposes these
/// candidates when administrator privileges are available.
/// </summary>
public static class SnapService
{
    private const string ListCommand = "LC_ALL=C snap list --all --unicode=never";

    private static readonly Regex SafeNamePattern = new(
        "^[a-z0-9][a-z0-9-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static async Task<List<SnapRevision>> ListDisabledRevisionsAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var result = await Task.Run(
            () => ShellHelper.EjecutarComoRoot(ListCommand, 60_000),
            cancellationToken);

        if (result.ExitCode != 0)
        {
            string detail = string.IsNullOrWhiteSpace(result.Stderr)
                ? result.Stdout.Trim()
                : result.Stderr.Trim();
            progress.Report($"[WARN] snap list failed: {detail}");
            return [];
        }

        var revisions = new List<SnapRevision>();
        foreach (string line in result.Stdout.Split(
                     '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TryParseListLine(line, out var revision) && revision.IsDisabled)
            {
                revisions.Add(revision);
            }
        }

        return revisions;
    }

    /// <summary>
    /// Parses one row of `snap list --all`:
    /// Name Version Rev Tracking Publisher Notes.
    /// </summary>
    internal static bool TryParseListLine(string line, out SnapRevision revision)
    {
        revision = null!;

        string text = line.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        string[] parts = text.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
        {
            return false;
        }

        string name = parts[0];
        if (!IsSafeSnapName(name))
        {
            // This also rejects the header ("Name Version Rev ...").
            return false;
        }

        if (!int.TryParse(
                parts[2],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int revisionNumber) ||
            revisionNumber <= 0)
        {
            return false;
        }

        string version = parts[1];
        string notes = parts.Length >= 6
            ? string.Join(' ', parts[5..])
            : string.Empty;

        revision = new SnapRevision(name, revisionNumber, version, notes);
        return true;
    }

    internal static bool IsDisabled(string notes) =>
        notes.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => string.Equals(part, "disabled", StringComparison.OrdinalIgnoreCase));

    internal static bool IsSafeSnapName(string name) =>
        name.Length is > 0 and <= 100 && SafeNamePattern.IsMatch(name);
}
