namespace CLEAN_Util.Models;

/// <summary>
/// Risk level of a cleanup action, shown in the UI and used to gate
/// confirmations. Maps to the green / yellow / red scale in the proposal.
/// </summary>
public enum RiskLevel
{
    /// <summary>Safe: caches, temporary files, trash. No system impact.</summary>
    Safe,

    /// <summary>Moderate: package caches, old logs, dev caches. Recoverable.</summary>
    Moderate,

    /// <summary>Advanced: kernels, snapshots, container stores. Needs review.</summary>
    Advanced
}
