using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Features.Recoveries.Request;

/// <summary>What a self-service recovery request comes to (contract.md §3.2, "Ask for a self-service recovery").</summary>
internal abstract record RequestRecoveryOutcome
{
    private RequestRecoveryOutcome()
    {
    }

    /// <summary>202: the recovery is pending.</summary>
    /// <param name="Recovery">The recovery.</param>
    internal sealed record Requested(Recovery Recovery) : RequestRecoveryOutcome;

    /// <summary>409: a recovery of the account is pending already (BP002-R12); nothing written.</summary>
    internal sealed record RecoveryPending : RequestRecoveryOutcome;

    /// <summary>422: fields of the body cannot be used, or the means to remove are not ones the account holds.</summary>
    /// <param name="Removes">Whether <c>removes</c> is at fault: empty, unreadable, or naming a means not held.</param>
    /// <param name="NewContact">Whether <c>new.contact</c> cannot be read as a contact.</param>
    /// <param name="NewCode">Whether <c>new.code</c> is not 8 digits.</param>
    internal sealed record Unusable(bool Removes, bool NewContact, bool NewCode) : RequestRecoveryOutcome;

    /// <summary>422: the new contact's code is wrong; its failure counted.</summary>
    internal sealed record Wrong : RequestRecoveryOutcome;

    /// <summary>410: the new contact's code expired, was replaced or was used.</summary>
    internal sealed record Expired : RequestRecoveryOutcome;

    /// <summary>429: the new contact is locked, or the requesting contact waits (ADR-ARCH-056 decision 1).</summary>
    /// <param name="RetryAt">From when to try again.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : RequestRecoveryOutcome;

    /// <summary>403: it adds a contact, the account keeps its factor, and no proof of it serves (BP002-R8).</summary>
    internal sealed record StrongerAuthenticationRequired : RequestRecoveryOutcome;

    /// <summary>409: it would remove every contact of the account.</summary>
    internal sealed record LeavesNoContact : RequestRecoveryOutcome;

    /// <summary>403: the session's sign-in contact is not one the recovery keeps (BP002-R9).</summary>
    internal sealed record ContactNotKept : RequestRecoveryOutcome;

    /// <summary>409: the new contact's account has a profile (BP002-R14), or the account holds it already.</summary>
    internal sealed record NewContactNotUsable : RequestRecoveryOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">Its class.</param>
    internal sealed record Unreadable(string Reason) : RequestRecoveryOutcome;
}
