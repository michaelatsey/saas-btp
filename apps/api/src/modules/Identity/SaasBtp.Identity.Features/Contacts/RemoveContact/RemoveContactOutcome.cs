using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Contacts.RemoveContact;

/// <summary>What removing a contact comes to (contract.md §3.2, "Remove a contact"; ADR-ARCH-057 decision 6).</summary>
internal abstract record RemoveContactOutcome
{
    private RemoveContactOutcome()
    {
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); no code or proof verified or counted, nothing written.</summary>
    internal sealed record RecoveryPending : RemoveContactOutcome;

    /// <summary>204: the account no longer holds the contact; every contact it held before is notified.</summary>
    /// <param name="Contact">The contact removed.</param>
    internal sealed record Removed(AccountContact Contact) : RemoveContactOutcome;

    /// <summary>
    /// 204: after a correct code, the account does not hold the contact; nothing written but the failure count's
    /// return to zero, the code not used, no notice (the maintainer's decision in #277's Scope).
    /// </summary>
    internal sealed record NotHeld : RemoveContactOutcome;

    /// <summary>409: after a correct code, it is the account's last contact; the account unchanged (BP002-R4).</summary>
    internal sealed record LastContact : RemoveContactOutcome;

    /// <summary>
    /// 403: no code, and no factor proof that serves this removal; nothing written (BP002-AC-28, BP002-AC-35).
    /// </summary>
    internal sealed record NotProved : RemoveContactOutcome;

    /// <summary>422: the contact cannot be read, or the code is not 8 digits; nothing read or written.</summary>
    /// <param name="ContactUnusable">Whether the contact cannot be read.</param>
    /// <param name="CodeMalformed">Whether the code is present and not 8 digits.</param>
    internal sealed record Unusable(bool ContactUnusable, bool CodeMalformed) : RemoveContactOutcome;

    /// <summary>422: a wrong code, counted.</summary>
    internal sealed record Wrong : RemoveContactOutcome;

    /// <summary>410: an expired, used or replaced code.</summary>
    internal sealed record Expired : RemoveContactOutcome;

    /// <summary>429: the contact is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : RemoveContactOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">The class of the reason, for the log.</param>
    internal sealed record Unreadable(string Reason) : RemoveContactOutcome;
}
