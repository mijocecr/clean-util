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

    /// <summary>Result of measuring a set of paths, including whether `du` succeeded.</summary>
    public sealed record SizeMeasurement(
        long Bytes,
        bool Measured,
        string? FailureReason = null);

    public static async Task<long> GetSizeAsync(
        IReadOnlyList<string> paths,
        bool asRoot,
        CancellationToken cancellationToken)
    {
        return (await MeasureAsync(paths, asRoot, cancellationToken)
            .ConfigureAwait(false)).Bytes;
    }

    /// <summary>
    /// Measures a set of paths and reports whether `du` succeeded. A zero size
    /// caused by a failed root measurement must not look like an empty cache.
    /// </summary>
    public static Task<SizeMeasurement> MeasureAsync(
        IReadOnlyList<string> paths,
        bool asRoot,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            long total = 0;
            string? failure = null;
            bool allMeasured = true;

            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var measurement = GetPathSize(path, asRoot, cancellationToken);
                total += measurement.Bytes;
                if (!measurement.Measured)
                {
                    allMeasured = false;
                    failure ??= $"could not measure {path}" +
                                (measurement.FailureReason is null
                                    ? string.Empty
                                    : $" ({measurement.FailureReason})");
                }
            }

            return new SizeMeasurement(total, allMeasured, failure);
        }, cancellationToken);
    }

    private static SizeMeasurement GetPathSize(
        string path,
        bool asRoot,
        CancellationToken cancellationToken)
    {
        string reason = "du failed";

        try
        {
            if (!asRoot)
            {
                if (File.Exists(path))
                {
                    return new SizeMeasurement(new FileInfo(path).Length, true);
                }

                if (!Directory.Exists(path))
                {
                    return new SizeMeasurement(0, true);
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
                return new SizeMeasurement(bytes, true);
            }

            reason = result.ExitCode != 0
                ? $"du exited with {result.ExitCode}"
                : "unexpected du output";
        }
        catch (Exception ex)
        {
            // Fall back to managed enumeration below.
            reason = ex.Message;
        }

        return MergeWithNet(new SizeMeasurement(0, false, reason), path, cancellationToken);
    }

    private static SizeMeasurement MergeWithNet(
        SizeMeasurement duResult,
        string path,
        CancellationToken cancellationToken)
    {
        long netBytes = CalculateWithNet(path, cancellationToken);
        return netBytes > 0
            ? new SizeMeasurement(netBytes, true, duResult.FailureReason)
            : duResult with { Bytes = 0 };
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
