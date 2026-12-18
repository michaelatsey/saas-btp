using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Contacts.AddContact;

/// <summary>What adding a contact comes to (contract.md §3.2, "Add a contact"; ADR-ARCH-057 decision 6).</summary>
internal abstract record AddContactOutcome
{
    private AddContactOutcome()
    {
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); no code or proof verified or counted, nothing written.</summary>
    internal sealed record RecoveryPending : AddContactOutcome;

    /// <summary>201: the account holds the contact from now, confirmed; the former contacts are notified.</summary>
    /// <param name="Contact">The contact added.</param>
    internal sealed record Added(AccountContact Contact) : AddContactOutcome;

    /// <summary>
    /// 201: the caller's account already held the contact; nothing written but the failure count's return
    /// to zero, the code not used, no notice (the maintainer's direction on #276).
    /// </summary>
    /// <param name="Contact">The contact as the account holds it.</param>
    internal sealed record AlreadyHeld(AccountContact Contact) : AddContactOutcome;

    /// <summary>422: a wrong or malformed code, or a pair that cannot be read.</summary>
    internal sealed record Wrong : AddContactOutcome;

    /// <summary>410: an expired, used or replaced code.</summary>
    internal sealed record Expired : AddContactOutcome;

    /// <summary>429: the contact is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : AddContactOutcome;

    /// <summary>
    /// 403: after a correct code, the account has a stronger factor and no proof of it serves this addition
    /// (BP002-AC-30); nothing written but the failure count's return to zero, the code not used, no notice (the
    /// maintainer's direction on #278).
    /// </summary>
    internal sealed record StrongerAuthenticationRequired : AddContactOutcome;

    /// <summary>409: after a correct code, another account holds the contact; neither account changes.</summary>
    internal sealed record BelongsToAnother : AddContactOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">The class of the reason, for the log.</param>
    internal sealed record Unreadable(string Reason) : AddContactOutcome;
}
