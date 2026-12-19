namespace SaasBtp.Identity.Features.Recoveries.Cancel;

/// <summary>What a cancel comes to (contract.md §3.2, "Cancel one's own recovery").</summary>
internal abstract record CancelRecoveryOutcome
{
    private CancelRecoveryOutcome()
    {
    }

    /// <summary>The recovery is cancelled.</summary>
    internal sealed record Cancelled : CancelRecoveryOutcome;

    /// <summary>The caller's sign-in contact is not one the recovery keeps.</summary>
    internal sealed record ContactNotKept : CancelRecoveryOutcome;

    /// <summary>The recovery took effect first.</summary>
    internal sealed record AlreadyTookEffect : CancelRecoveryOutcome;

    /// <summary>No recovery of the account is pending.</summary>
    internal sealed record NothingToCancel : CancelRecoveryOutcome;
}
