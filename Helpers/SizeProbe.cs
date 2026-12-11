using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Measures the size of cleanup targets. System paths are measured with sudo,
/// user paths never run as root. The result is the apparent size reported by
/// `du -B1`, which is accurate enough for cleanup previews.
/// </summary>
public static class SizeProbe
{
    private const int MeasurementTimeoutMs = 120_000;

    public static Task<long> GetSizeAsync(
        IReadOnlyList<string> paths,
        bool asRoot,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            long total = 0;
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += GetPathSize(path, asRoot, cancellationToken);
            }

            return total;
        }, cancellationToken);
    }

    private static long GetPathSize(string path, bool asRoot, CancellationToken cancellationToken)
    {
        try
        {
            if (!asRoot)
            {
                if (File.Exists(path))
                {
                    return new FileInfo(path).Length;
                }

                if (!Directory.Exists(path))
                {
                    return 0;
                }
            }

            // Running du as root also works for targets the user cannot stat
            // (for example /var/lib/docker or snap revision files).
            var command = $"du -sx -B1 -- {ShellHelper.Quote(path)}";
            var result = asRoot
                ? ShellHelper.EjecutarComoRoot(command, MeasurementTimeoutMs)
                : ShellHelper.Ejecutar(command, MeasurementTimeoutMs);

            if (result.ExitCode == 0 && TryParseDu(result.Stdout, out var bytes))
            {
                return bytes;
            }
        }
        catch (Exception)
        {
            // Fall back to managed enumeration below.
        }

        return CalculateWithNet(path, cancellationToken);
    }

    /// <summary>Parses the first field of `du -B1` ("1234\t/path").</summary>
    internal static bool TryParseDu(string output, out long bytes)
    {
        bytes = 0;
        var line = output.Trim();
        if (line.Length == 0)
        {
            return false;
        }

        var firstField = line.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries)[0];
        return long.TryParse(firstField, NumberStyles.Integer, CultureInfo.InvariantCulture, out bytes)
               && bytes >= 0;
    }

    private static long CalculateWithNet(string path, CancellationToken cancellationToken)
    {
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(path);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            try
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    try
                    {
                        total += new FileInfo(file).Length;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Unreadable file: keep measuring the rest.
                    }
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    try
                    {
                        var attributes = File.GetAttributes(child);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }

                        pending.Push(child);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Unreadable child: keep measuring the rest.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable directory: keep measuring the rest.
            }
        }

        return total;
    }
}
