using System;
using System.IO;

namespace CLEAN_Util.Helpers;

/// <summary>Locates executables on PATH without starting a shell.</summary>
public static class CommandLocator
{
    public static bool Exists(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(directory, executable)))
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry: ignore it.
            }
        }

        return false;
    }
}
