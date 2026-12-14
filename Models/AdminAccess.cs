namespace CLEAN_Util.Models;

/// <summary>
/// User-visible state of administrator access. The GUI starts in user-only
/// mode and only enables privileged modules after the user asks for it.
/// </summary>
public static class AdminAccess
{
    public const string UserOnlyMode = "Mode: User only";
    public const string AdministratorMode = "Mode: Administrator / audit";

    /// <summary>Status-bar text for the current mode.</summary>
    public static string ModeText(bool administrator) =>
        administrator ? AdministratorMode : UserOnlyMode;

    /// <summary>Short privilege label used in the system summary.</summary>
    public static string PrivilegeLabel(bool administrator, bool sudoAvailable) =>
        administrator
            ? "Administrator"
            : sudoAvailable
                ? "User only (sudo available)"
                : "User only";

    /// <summary>Only an authenticated administrator session may run system modules.</summary>
    public static bool SystemModulesEnabled(bool administrator) => administrator;
}
