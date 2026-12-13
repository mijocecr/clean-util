namespace CLEAN_Util.Models;

/// <summary>Result of checking whether a package manager is currently busy.</summary>
public enum PackageManagerLockState
{
    /// <summary>No marker, lock or running process was found.</summary>
    Free,

    /// <summary>The manager is using its database or cache right now.</summary>
    Busy,

    /// <summary>The lock could not be verified because a probe failed.</summary>
    Unknown
}

/// <summary>
/// Read-only result of a package-manager lock probe. A busy manager must never
/// have its cache touched; an unknown state is reported to the user but does not
/// silently turn a normal cleanup into a destructive guess.
/// </summary>
public sealed record PackageManagerLockStatus(
    PackageManagerLockState State,
    string Manager,
    string? Reason)
{
    public bool IsBusy => State == PackageManagerLockState.Busy;

    public bool IsUnknown => State == PackageManagerLockState.Unknown;

    public static PackageManagerLockStatus Free(string manager) =>
        new(PackageManagerLockState.Free, manager, null);

    public static PackageManagerLockStatus Busy(string manager, string reason) =>
        new(PackageManagerLockState.Busy, manager, reason);

    public static PackageManagerLockStatus Unknown(string manager, string reason) =>
        new(PackageManagerLockState.Unknown, manager, reason);
}
