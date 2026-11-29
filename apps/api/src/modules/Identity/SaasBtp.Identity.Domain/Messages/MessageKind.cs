namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// The messages of contract.md section 7, one per row of its SMS table, in its order. The sign-in
/// code and any code proving a contact share one row, one text and one subject, so one kind.
/// </summary>
public enum MessageKind
{
    /// <summary>The sign-in code, and any code proving a contact.</summary>
    Code = 1,

    /// <summary>The code that stops a recovery (ADR-ARCH-049 decision 3).</summary>
    StopCode = 2,

    /// <summary>A contact was added.</summary>
    ContactAdded = 3,

    /// <summary>A contact was removed.</summary>
    ContactRemoved = 4,

    /// <summary>A contact was replaced.</summary>
    ContactChanged = 5,

    /// <summary>The factor was registered (ADR-ARCH-048).</summary>
    FactorRegistered = 6,

    /// <summary>The factor was replaced.</summary>
    FactorReplaced = 7,

    /// <summary>The factor was removed.</summary>
    FactorRemoved = 8,

    /// <summary>A recovery was requested, with the stop link: to a suspended contact, or to a kept contact when the factor is removed.</summary>
    RecoveryRequestedWithStopLink = 9,

    /// <summary>A recovery was requested, cancel only: to another kept contact.</summary>
    RecoveryRequestedCancelOnly = 10,

    /// <summary>An assisted recovery was requested: to every former contact, with the stop link.</summary>
    AssistedRecoveryRequested = 11,

    /// <summary>A recovery took effect.</summary>
    RecoveryTookEffect = 12,

    /// <summary>A recovery was stopped.</summary>
    RecoveryStopped = 13,

    /// <summary>A recovery was cancelled by its requester.</summary>
    RecoveryCancelled = 14,

    /// <summary>A recovery did not take effect (BP002-R14).</summary>
    RecoveryDidNotTakeEffect = 15,

    /// <summary>An account was ended (BP002-R14).</summary>
    AccountEnded = 16,

    /// <summary>The assisted request's code, to the new contact.</summary>
    AssistedRequestCode = 17,
}
