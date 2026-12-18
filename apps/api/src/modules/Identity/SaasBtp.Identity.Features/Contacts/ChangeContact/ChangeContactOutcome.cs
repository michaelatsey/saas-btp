using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Contacts.ChangeContact;

/// <summary>What changing a contact comes to (contract.md §3.2, "Change a contact"; ADR-ARCH-057 decision 6).</summary>
internal abstract record ChangeContactOutcome
{
    private ChangeContactOutcome()
    {
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); no code or proof verified or counted, nothing written.</summary>
    internal sealed record RecoveryPending : ChangeContactOutcome;

    /// <summary>200: the account holds the new contact and no longer the former; the former contacts are notified.</summary>
    /// <param name="Account">The account as changed.</param>
    internal sealed record Changed(Account Account) : ChangeContactOutcome;

    /// <summary>
    /// 200: after correct codes, the account already holds the new contact, or it is the former one; nothing
    /// written but the failure counts' return to zero, neither code used, no notice (the maintainer's decision in
    /// #277's Scope).
    /// </summary>
    /// <param name="Account">The account as it is.</param>
    internal sealed record Unchanged(Account Account) : ChangeContactOutcome;

    /// <summary>
    /// 403: after a correct new code, no code for the former contact and no stronger factor; or, after correct codes,
    /// the account does not hold it; nothing written but the failure counts' return to zero (the maintainer's decision
    /// in #277's Scope).
    /// </summary>
    internal sealed record NotProved : ChangeContactOutcome;

    /// <summary>
    /// 403: after correct codes, the account has a stronger factor and no <c>changeContact</c> proof of it for the new
    /// contact serves; nothing written but the failure counts' return to zero, no code used, no notice (the
    /// maintainer's direction on #278; #279).
    /// </summary>
    internal sealed record StrongerAuthenticationRequired : ChangeContactOutcome;

    /// <summary>409: after correct codes, another account holds the new contact; neither account changes.</summary>
    internal sealed record BelongsToAnother : ChangeContactOutcome;

    /// <summary>422: fields of the body at fault, nothing read or written.</summary>
    /// <param name="ContactFields">The contact fields that cannot be read.</param>
    /// <param name="CodeFields">The code fields missing, for the new contact, or not 8 digits.</param>
    internal sealed record Unusable(IReadOnlyList<string> ContactFields, IReadOnlyList<string> CodeFields) : ChangeContactOutcome;

    /// <summary>422: the code of <paramref name="Field"/> is wrong, counted.</summary>
    /// <param name="Field">The code's field.</param>
    internal sealed record Wrong(string Field) : ChangeContactOutcome;

    /// <summary>410: an expired, used or replaced code.</summary>
    internal sealed record Expired : ChangeContactOutcome;

    /// <summary>429: the contact is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : ChangeContactOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">The class of the reason, for the log.</param>
    internal sealed record Unreadable(string Reason) : ChangeContactOutcome;
}
