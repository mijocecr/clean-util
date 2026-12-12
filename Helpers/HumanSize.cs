using System;
using System.Globalization;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Parses the human-readable sizes printed by Snapper, Docker and similar
/// tools ("1.2 GiB", "374MB", "1.113GB (79%)"). It keeps binary units binary
/// and decimal units decimal so previews match what the tool reported.
/// </summary>
public static class HumanSize
{
    public static long Parse(string? value) =>
        TryParse(value, out var bytes) ? bytes : 0;

    public static bool TryParse(string? value, out long bytes)
    {
        bytes = 0;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string text = value.Trim();

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw))
        {
            if (raw < 0)
            {
                return false;
            }

            bytes = raw;
            return true;
        }

        int numberEnd = 0;
        while (numberEnd < text.Length &&
               (char.IsDigit(text[numberEnd]) || text[numberEnd] is '.' or ','))
        {
            numberEnd++;
        }

        if (numberEnd == 0)
        {
            return false;
        }

        string numberText = text[..numberEnd].Replace(',', '.');
        if (!double.TryParse(
                numberText,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double amount) ||
            amount < 0)
        {
            return false;
        }

        // Some tools insert a placeholder such as '?' instead of a
        // non-breaking space when running under LC_ALL=C, so skip anything
        // that is not part of the unit instead of only whitespace.
        int unitStart = numberEnd;
        while (unitStart < text.Length && !char.IsLetter(text[unitStart]))
        {
            unitStart++;
        }

        int unitEnd = unitStart;
        while (unitEnd < text.Length && char.IsLetter(text[unitEnd]))
        {
            unitEnd++;
        }

        string unit = text[unitStart..unitEnd].ToUpperInvariant();
        double multiplier = unit switch
        {
            "" or "B" => 1,
            "K" or "KB" => 1000d,
            "KIB" => 1024d,
            "M" or "MB" => 1000d * 1000,
            "MIB" => 1024d * 1024,
            "G" or "GB" => 1000d * 1000 * 1000,
            "GIB" => 1024d * 1024 * 1024,
            "T" or "TB" => 1000d * 1000 * 1000 * 1000,
            "TIB" => 1024d * 1024 * 1024 * 1024,
            _ => 0
        };

        if (multiplier == 0)
        {
            return false;
        }

        double result = amount * multiplier;
        bytes = result >= long.MaxValue ? long.MaxValue : (long)Math.Round(result);
        return true;
    }
}
