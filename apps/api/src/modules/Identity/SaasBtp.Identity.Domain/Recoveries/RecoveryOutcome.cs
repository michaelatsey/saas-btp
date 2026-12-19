namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>How a recovery ended (contract.md §5; ADR-ARCH-049 decision 6, ADR-ARCH-054 decision 3).</summary>
public enum RecoveryOutcome
{
    /// <summary>What it removes was removed and its new contact added.</summary>
    TookEffect = 1,

    /// <summary>Its new contact's account had a profile by then (BP002-R14): nothing changed, and the person is told.</summary>
    DidNotTakeEffect = 2,

    /// <summary>Stopped by whoever proved a contact it suspends, or stopped it from its notice (TSK-7, BP002-R11): nothing changed.</summary>
    Stopped = 3,

    /// <summary>Cancelled signed in with a contact it keeps (TSK-7, ADR-ARCH-049 decision 2): nothing changed.</summary>
    Cancelled = 4,
}
