using System;
using System.IO;
using System.Text;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Resolves the mount entry that backs a path from /proc/self/mounts. It is a
/// read-only file read: no shell, no root and no extra process.
/// </summary>
public static class MountInfoProbe
{
    public const string SystemMountPoint = "/";
    public const string MountsFile = "/proc/self/mounts";

    public static RootMountInfo Read(
        string mountPoint = SystemMountPoint,
        string mountsFile = MountsFile)
    {
        try
        {
            foreach (var line in File.ReadLines(mountsFile))
            {
                var mount = Parse(line, mountPoint);
                if (mount is not null)
                {
                    return mount;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            // /proc may not be mounted in a chroot or a restricted container.
        }

        return RootMountInfo.Unavailable;
    }

    /// <summary>Parses one /proc/self/mounts line for the requested mount point.</summary>
    internal static RootMountInfo? Parse(string line, string mountPoint = SystemMountPoint)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 4)
        {
            return null;
        }

        var target = Unescape(fields[1]);
        if (!string.Equals(target, mountPoint, StringComparison.Ordinal))
        {
            return null;
        }

        return new RootMountInfo
        {
            Source = Unescape(fields[0]),
            FileSystem = Unescape(fields[2]),
            MountPoint = target,
            Options = Unescape(fields[3])
        };
    }

    /// <summary>
    /// Parses the raw SOURCE,FSTYPE,OPTIONS line printed by findmnt. It is only
    /// used as a fallback when /proc/self/mounts is not available.
    /// </summary>
    internal static RootMountInfo? ParseFindmnt(
        string output,
        string mountPoint = SystemMountPoint)
    {
        var line = output.Trim();
        if (line.Length == 0)
        {
            return null;
        }

        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 3)
        {
            return null;
        }

        var (source, subvolume) = SplitSource(Unescape(fields[0]));
        var options = Unescape(fields[2]);
        if (subvolume is not null && !options.Contains("subvol=", StringComparison.Ordinal))
        {
            options = options.Length == 0 ? $"subvol={subvolume}" : $"{options},subvol={subvolume}";
        }

        return new RootMountInfo
        {
            Source = source,
            FileSystem = Unescape(fields[1]),
            MountPoint = mountPoint,
            Options = options
        };
    }

    /// <summary>Strips the "[/@]" subvolume suffix that findmnt appends to the source.</summary>
    internal static (string Source, string? Subvolume) SplitSource(string source)
    {
        var start = source.IndexOf("[/", StringComparison.Ordinal);
        if (start > 0 && source.EndsWith(']'))
        {
            return (source[..start], source[(start + 1)..^1]);
        }

        return (source, null);
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\'))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 3 < value.Length &&
                IsOctal(value[i + 1]) && IsOctal(value[i + 2]) && IsOctal(value[i + 3]))
            {
                builder.Append((char)((value[i + 1] - '0') * 64
                                      + (value[i + 2] - '0') * 8
                                      + (value[i + 3] - '0')));
                i += 3;
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }

    private static bool IsOctal(char value) => value is >= '0' and <= '7';
}
