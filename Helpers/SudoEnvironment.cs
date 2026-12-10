using System;
using System.Collections.Generic;
using System.Linq;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Checks whether the user running the session can use sudo.
///
/// Without administrator privileges CLEAN-Util cannot run system cleanup
/// modules, so this is detected at startup to warn the user instead of asking
/// for a password that would never work. Detection is distribution and locale
/// independent: it relies on sudo group membership and on classifying
/// `sudo -n -l` with LC_ALL=C.
/// </summary>
public static class SudoEnvironment
{
    // Groups that grant sudo on the main distributions:
    // Debian/Ubuntu use "sudo"; Fedora/RHEL/Arch/openSUSE use "wheel";
    // some old Debian installs used "admin".
    private static readonly string[] SudoGroups = ["sudo", "wheel", "admin"];

    // Facts collected from the system, separated from the decision so they can
    // be tested without touching the real system.
    public readonly record struct Probe(
        bool IsRoot,
        bool SudoBinaryPresent,
        IReadOnlyList<string> Groups,
        int NonInteractiveExitCode,
        string NonInteractiveOutput);

    /// <summary>Does the user belong to any group that grants sudo?</summary>
    public static bool IsInSudoGroup(IReadOnlyList<string> groups) =>
        groups.Any(group => SudoGroups.Contains(group, StringComparer.OrdinalIgnoreCase));

    /// <summary>Decides whether the user can use sudo from the collected facts.</summary>
    public static bool HasSudoAccess(in Probe probe)
    {
        // root does not need sudo.
        if (probe.IsRoot)
        {
            return true;
        }

        // Without the sudo binary there are no privileges to obtain.
        if (!probe.SudoBinaryPresent)
        {
            return false;
        }

        // Belonging to a sudo/wheel/admin group is the usual path.
        if (IsInSudoGroup(probe.Groups))
        {
            return true;
        }

        // `sudo -n -l` without a password only succeeds with NOPASSWD (exit 0),
        // but a normal sudoer also runs it: in that case it answers
        // "a password is required". LC_ALL=C keeps the message in English.
        if (probe.NonInteractiveExitCode == 0)
        {
            return true;
        }

        if (probe.NonInteractiveOutput.Contains("password is required", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Any other case ("is not in the sudoers file",
        // "is not allowed to run sudo", ...) means the user cannot.
        return false;
    }

    /// <summary>Collects the facts from the current system.</summary>
    public static Probe Inspect()
    {
        if (!OperatingSystem.IsLinux())
        {
            // Outside Linux the app is not blocked: it targets Linux, but it
            // should not prevent execution on other platforms.
            return new Probe(true, true, Array.Empty<string>(), 0, "");
        }

        var uid = ShellHelper.Ejecutar("id -u 2>/dev/null");
        bool isRoot = uid.ExitCode == 0 && uid.Stdout.Trim() == "0";

        var sudo = ShellHelper.Ejecutar("command -v sudo 2>/dev/null");
        bool sudoPresent = sudo.ExitCode == 0 && !string.IsNullOrWhiteSpace(sudo.Stdout);

        var groupsOut = ShellHelper.Ejecutar("id -nG 2>/dev/null");
        var groups = groupsOut.Stdout
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        int exit = -1;
        string output = "";

        if (sudoPresent && !isRoot)
        {
            // -n avoids any interactive request; LC_ALL=C fixes the message
            // language so it can be classified without locale dependencies.
            var list = ShellHelper.Ejecutar("LC_ALL=C sudo -n -l 2>&1");
            exit = list.ExitCode;
            output = (list.Stdout + "\n" + list.Stderr).Trim();
        }

        return new Probe(isRoot, sudoPresent, groups, exit, output);
    }

    public static bool CurrentUserHasSudo() => HasSudoAccess(Inspect());
}
