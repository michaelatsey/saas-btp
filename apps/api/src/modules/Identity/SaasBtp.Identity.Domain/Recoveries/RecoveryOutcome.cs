namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>How a recovery ended at its effect (contract.md §5; ADR-ARCH-054 decision 3). Its stop and its cancellation come with #283 and #284.</summary>
public enum RecoveryOutcome
{
    /// <summary>What it removes was removed and its new contact added.</summary>
    TookEffect = 1,

    /// <summary>Its new contact's account had a profile by then (BP002-R14): nothing changed, and the person is told.</summary>
    DidNotTakeEffect = 2,
}
