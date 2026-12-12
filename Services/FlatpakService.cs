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
/// application uses. Locale and debug extensions are intentionally left to
/// <c>flatpak uninstall --unused</c>, which removes them together with their
/// unused parent runtime, so the scan never has to model extension graphs.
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

        var used = SplitLines(apps.Stdout).ToList();
        var unused = SelectUnusedRuntimes(SplitLines(runtimes.Stdout), used, out long bytes);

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
    /// Keeps runtime lines whose ref is not used by any application. Accepted
    /// lines look like "org.gnome.Platform/x86_64/46\t1.2 GB".
    /// </summary>
    internal static List<string> SelectUnusedRuntimes(
        IEnumerable<string> runtimeLines,
        IEnumerable<string> usedRuntimes,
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

            if (!IsSafeFlatpakReference(reference) || IsRuntimeUsed(reference, used))
            {
                continue;
            }

            unused.Add(reference);
            bytes += HumanSize.Parse(sizeText);
        }

        return unused;
    }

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
