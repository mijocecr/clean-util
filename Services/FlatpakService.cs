using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Helpers;

namespace CLEAN_Util.Services;

/// <summary>Unused base runtimes in one Flatpak installation.</summary>
public sealed record FlatpakUnusedRuntimes(
    string Installation,
    bool AsRoot,
    string RootDirectory,
    IReadOnlyList<string> Runtimes,
    long EstimatedBytes)
{
    public string DisplayName => Installation == "system" ? "system" : "user";

    public string UninstallCommand =>
        $"flatpak uninstall --unused --assumeyes --noninteractive --{Installation}";
}

/// <summary>
/// Read-only Flatpak discovery. It lists base runtimes that no installed
/// application uses and that are not pinned. Extensions (locale, GL, codecs
/// and so on) are discovered through <c>flatpak info --show-extensions</c> so
/// they are never reported as unused base runtimes. Extensions of an unused
/// runtime are removed together with it by <c>flatpak uninstall --unused</c>
/// but are not counted in the estimate, which therefore remains a lower bound.
/// </summary>
public static class FlatpakService
{
    public static async Task<List<FlatpakUnusedRuntimes>> ListUnusedRuntimesAsync(
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var results = new List<FlatpakUnusedRuntimes>();

        if (!CommandLocator.Exists("flatpak"))
        {
            return results;
        }

        await AddInstallationAsync(
            results, "system", canUseRoot, progress, cancellationToken);
        await AddInstallationAsync(
            results, "user", canUseRoot, progress, cancellationToken);

        return results;
    }

    private static async Task AddInstallationAsync(
        List<FlatpakUnusedRuntimes> results,
        string installation,
        bool canUseRoot,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        // A system-wide uninstall is only useful when sudo can run it.
        if (installation == "system" && !canUseRoot)
        {
            return;
        }

        string root = installation == "system"
            ? "/var/lib/flatpak"
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share", "flatpak");

        if (!Directory.Exists(root))
        {
            return;
        }

        var runtimes = await RunAsync(
            $"LC_ALL=C flatpak list --{installation} --runtime --columns=ref,size",
            cancellationToken);

        if (runtimes.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] flatpak list --{installation} failed: " +
                FirstError(runtimes.Stderr, runtimes.Stdout));
            return;
        }

        var apps = await RunAsync(
            $"LC_ALL=C flatpak list --{installation} --app --columns=runtime",
            cancellationToken);

        if (apps.ExitCode != 0)
        {
            progress.Report(
                $"[WARN] flatpak app list --{installation} failed: " +
                FirstError(apps.Stderr, apps.Stdout));
            return;
        }

        var pins = await RunAsync(
            $"LC_ALL=C flatpak pin --{installation}",
            cancellationToken);

        // `flatpak uninstall --unused` never removes pinned runtimes, so they
        // must not be offered even when no application uses them.
        var pinned = pins.ExitCode == 0
            ? ParsePinPatterns(pins.Stdout).ToList()
            : [];

        var runtimeLines = SplitLines(runtimes.Stdout).ToList();
        var used = SplitLines(apps.Stdout).ToList();
        await AddExtensionReferencesAsync(
            used, runtimeLines, installation, cancellationToken);

        var unused = SelectUnusedRuntimes(runtimeLines, used, pinned, out long bytes);

        if (unused.Count == 0 || bytes <= 0)
        {
            return;
        }

        results.Add(new FlatpakUnusedRuntimes(
            installation,
            installation == "system",
            root,
            unused,
            bytes));

        progress.Report(
            $"[INFO] Flatpak {installation}: {unused.Count} unused runtime(s), " +
            $"{ByteFormatter.Format(bytes)}.");
    }

    /// <summary>
    /// Adds the extensions of every installed ref to the used set. Flatpak
    /// extensions are runtime refs too (locale, GL, codecs, openh264...), but
    /// no application references them directly, so without this step they
    /// would be mistaken for unused base runtimes.
    /// </summary>
    private static async Task AddExtensionReferencesAsync(
        List<string> used,
        IEnumerable<string> runtimeLines,
        string installation,
        CancellationToken cancellationToken)
    {
        var references = runtimeLines
            .Select(GetReference)
            .Concat(used)
            .Where(IsSafeFlatpakReference)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (string reference in references)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var info = await RunAsync(
                $"LC_ALL=C flatpak info --{installation} --show-extensions " +
                ShellHelper.Quote(reference),
                cancellationToken);

            if (info.ExitCode != 0)
            {
                continue;
            }

            used.AddRange(ParseExtensionReferences(info.Stdout));
        }
    }

    /// <summary>
    /// Reads "Extension: runtime/org.gnome.Platform.Locale/x86_64/51" lines
    /// printed by <c>flatpak info --show-extensions</c>.
    /// </summary>
    internal static IEnumerable<string> ParseExtensionReferences(string output)
    {
        const string prefix = "Extension: runtime/";

        foreach (string line in SplitLines(output))
        {
            string text = line.Trim();
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string reference = text[prefix.Length..].Trim();
            if (IsSafeFlatpakReference(reference))
            {
                yield return reference;
            }
        }
    }

    internal static string GetReference(string runtimeLine)
    {
        string text = runtimeLine.Trim();
        int separator = text.IndexOf('\t');
        return (separator >= 0 ? text[..separator] : text).Trim();
    }

    /// <summary>
    /// Reads pinned runtime patterns printed by <c>flatpak pin</c>, for example
    /// "  runtime/org.freedesktop.Platform/x86_64/24.08".
    /// </summary>
    internal static IEnumerable<string> ParsePinPatterns(string output)
    {
        const string prefix = "runtime/";

        foreach (string line in SplitLines(output))
        {
            string text = line.Trim();
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string pattern = text[prefix.Length..].Trim();
            if (IsSafePinPattern(pattern))
            {
                yield return pattern;
            }
        }
    }

    internal static bool IsPinned(string reference, IEnumerable<string> pinnedPatterns)
    {
        foreach (string pattern in pinnedPatterns)
        {
            if (pattern.IndexOf('*') < 0)
            {
                if (string.Equals(reference, pattern, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (WildcardMatches(pattern, reference))
            {
                return true;
            }
        }

        return false;
    }

    private static bool WildcardMatches(string pattern, string value)
    {
        int patternIndex = 0;
        int valueIndex = 0;
        int starIndex = -1;
        int starValueIndex = 0;

        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length &&
                pattern[patternIndex] == value[valueIndex])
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

    /// <summary>
    /// Keeps runtime lines whose ref is not used by any application and is not
    /// pinned. Accepted lines look like
    /// "org.gnome.Platform/x86_64/46\t1.2 GB".
    /// </summary>
    internal static List<string> SelectUnusedRuntimes(
        IEnumerable<string> runtimeLines,
        IEnumerable<string> usedRuntimes,
        IEnumerable<string> pinnedPatterns,
        out long bytes)
    {
        bytes = 0;
        var used = usedRuntimes
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .ToList();

        var unused = new List<string>();

        foreach (string line in runtimeLines)
        {
            string text = line.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            int separator = text.IndexOf('\t');
            string reference = separator >= 0 ? text[..separator].Trim() : text;
            string sizeText = separator >= 0 ? text[(separator + 1)..].Trim() : string.Empty;

            if (!IsSafeFlatpakReference(reference) ||
                IsRuntimeUsed(reference, used) ||
                IsPinned(reference, pinnedPatterns))
            {
                continue;
            }

            unused.Add(reference);
            bytes += HumanSize.Parse(sizeText);
        }

        return unused;
    }

    internal static List<string> SelectUnusedRuntimes(
        IEnumerable<string> runtimeLines,
        IEnumerable<string> usedRuntimes,
        out long bytes) =>
        SelectUnusedRuntimes(runtimeLines, usedRuntimes, [], out bytes);

    internal static bool IsRuntimeUsed(string reference, IEnumerable<string> usedRuntimes)
    {
        foreach (string used in usedRuntimes)
        {
            if (used.Length == 0)
            {
                continue;
            }

            // The app runtime field is normally a full ref. Older Flatpak
            // versions may print only the application ID; compare both forms.
            if (string.Equals(reference, used, StringComparison.Ordinal) ||
                reference.StartsWith(used + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsSafeFlatpakReference(string reference)
    {
        if (reference.Length is < 5 or > 255 ||
            !reference.Contains('/', StringComparison.Ordinal) ||
            reference.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = reference.Split('/');
        return parts.Length >= 3 &&
               parts.All(part => part.Length > 0) &&
               reference.All(character =>
                   char.IsAsciiLetterOrDigit(character) ||
                   character is '.' or '_' or '-' or '/');
    }

    internal static bool IsSafePinPattern(string pattern)
    {
        if (pattern.Length is < 5 or > 255 ||
            !pattern.Contains('/', StringComparison.Ordinal) ||
            pattern.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = pattern.Split('/');
        return parts.Length >= 3 &&
               parts.All(part => part.Length > 0) &&
               pattern.All(character =>
                   char.IsAsciiLetterOrDigit(character) ||
                   character is '.' or '_' or '-' or '/' or '*');
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        string command,
        CancellationToken cancellationToken) =>
        Task.Run(() => ShellHelper.Ejecutar(command, 60_000), cancellationToken);

    private static IEnumerable<string> SplitLines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0);

    private static string FirstError(string stderr, string stdout)
    {
        string detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return detail.Trim();
    }
}
