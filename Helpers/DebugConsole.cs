using System;
using System.IO;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Diagnostic output for helpers and views. Messages go to a rotating log file
/// so they never interfere with the CLI menus or the GUI console.
/// </summary>
public static class DebugConsole
{
    private static readonly object Lock = new();

    private static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config",
        "clean-util",
        "clean-util.log");

    public static void WriteLine(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            var path = LogPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            if (File.Exists(path) && new FileInfo(path).Length > 5 * 1024 * 1024)
            {
                var backup = path + ".1";
                if (File.Exists(backup))
                {
                    File.Delete(backup);
                }

                File.Move(path, backup);
            }

            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message.TrimEnd()}{Environment.NewLine}";
            lock (Lock)
            {
                File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Diagnostics must never break the application or the CLI.
        }
    }

    public static void WriteLine(object? value) => WriteLine(value?.ToString());
}
