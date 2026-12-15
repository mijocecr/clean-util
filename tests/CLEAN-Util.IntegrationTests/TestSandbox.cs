using System;
using System.Collections.Generic;
using System.IO;
using CLEAN_Util.Models;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Isolated filesystem + PATH fixture for destructive-action tests. Every
/// command, cache and home directory lives under a temporary root, so the
/// tests never read or write the real host caches.
/// </summary>
internal sealed class TestSandbox : IDisposable
{
    private const string LogVariable = "CLEAN_UTIL_TEST_LOG";

    private readonly string _originalPath;
    private readonly string? _originalHome;
    private readonly string? _originalCacheHome;
    private readonly string? _originalDataHome;
    private readonly string? _originalConfigHome;
    private readonly string? _originalLog;

    public TestSandbox()
    {
        Root = Path.Combine(
            Path.GetTempPath(), "clean-util-it-" + Guid.NewGuid().ToString("N"));
        Bin = Path.Combine(Root, "bin");
        Home = Path.Combine(Root, "home");
        LogPath = Path.Combine(Root, "commands.log");

        Directory.CreateDirectory(Bin);
        Directory.CreateDirectory(Home);
        File.WriteAllText(LogPath, string.Empty);

        _originalPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        _originalHome = Environment.GetEnvironmentVariable("HOME");
        _originalCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        _originalDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        _originalConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        _originalLog = Environment.GetEnvironmentVariable(LogVariable);

        Environment.SetEnvironmentVariable("HOME", Home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(Home, ".cache"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(Home, ".local", "share"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(Home, ".config"));
        Environment.SetEnvironmentVariable(LogVariable, LogPath);
        Environment.SetEnvironmentVariable(
            "PATH", Bin + Path.PathSeparator + _originalPath);
    }

    public string Root { get; }

    public string Bin { get; }

    public string Home { get; }

    public string LogPath { get; }

    public IReadOnlyList<string> CommandLog =>
        File.Exists(LogPath) ? File.ReadAllLines(LogPath) : [];

    public string ReadLog() => File.Exists(LogPath) ? File.ReadAllText(LogPath) : string.Empty;

    public void ClearLog() => File.WriteAllText(LogPath, string.Empty);

    /// <summary>
    /// Installs an executable script in the sandbox PATH. The script records
    /// its invocation before running the supplied body.
    /// </summary>
    public void AddExecutable(string name, string body)
    {
        string path = Path.Combine(Bin, name);
        string script =
            "#!/usr/bin/env bash\n" +
            $"printf '%s\\n' \"$0 $*\" >> {Quote(LogPath)}\n" +
            body.TrimEnd() + "\n";

        File.WriteAllText(path, script);

        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// Fake sudo that never touches the real credential store or system
    /// privileges. It accepts the password on stdin (but ignores it) and runs
    /// the captured command as the current user inside the sandbox.
    /// </summary>
    public void AddFakeSudo()
    {
        AddExecutable(
            "sudo",
            """
            if [ "$1" = "-S" ] && [ "$4" = "-v" ]; then
              cat >/dev/null
              exit 0
            fi
            if [ "$1" = "-n" ] && [ "$2" = "-v" ]; then
              exit 0
            fi
            if [ "$1" = "-n" ] && [ "$2" = "--" ] && [ "$3" = "/bin/bash" ] && [ "$4" = "-c" ]; then
              exec /bin/bash -c "$5"
            fi
            exit 2
            """);
    }

    public void Dispose()
    {
        Credenciales.Clear();

        Restore("PATH", _originalPath);
        Restore("HOME", _originalHome);
        Restore("XDG_CACHE_HOME", _originalCacheHome);
        Restore("XDG_DATA_HOME", _originalDataHome);
        Restore("XDG_CONFIG_HOME", _originalConfigHome);
        Restore(LogVariable, _originalLog);

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the temporary tree is safe to leave behind.
        }
    }

    private static void Restore(string name, string? value) =>
        Environment.SetEnvironmentVariable(name, value);

    private static string Quote(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
