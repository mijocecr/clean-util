using System.Globalization;

namespace CLEAN_Util.Helpers;

/// <summary>Formats byte counts for the GUI, the CLI and the log.</summary>
public static class ByteFormatter
{
    public static string Format(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int index = 0;

        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0
            ? $"{value:0} {units[index]}"
            : $"{value.ToString("0.0", CultureInfo.InvariantCulture)} {units[index]}";
    }
}
