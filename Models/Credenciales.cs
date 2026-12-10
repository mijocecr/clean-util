namespace CLEAN_Util.Models;

/// <summary>
/// In-memory admin credential. It is never written to disk, argv or logs and
/// must be cleared as soon as the operation finishes or fails.
/// </summary>
public static class Credenciales
{
    public static string? AdminPassword { get; set; }

    public static void Clear() => AdminPassword = null;
}
