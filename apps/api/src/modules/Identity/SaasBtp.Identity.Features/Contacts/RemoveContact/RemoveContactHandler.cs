using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Contacts.RemoveContact;

/// <summary>
/// Removes a contact from the caller's account with the code sent to it (TSK-4; contract.md §3.2, "Remove a
/// contact"; BP002-AC-26 to BP002-AC-28; INV-ACCESS-11; #277), for an account without a stronger factor.
/// </summary>
/// <remarks>
/// <para>
/// The body first, before anything is held (contract.md §3.2's order): a contact that cannot be read, or a code
/// present and not 8 digits, is answered 422 naming the field at fault; then a request without a code, which no
/// factor proof replaces yet (the factor-proof sub-issue), is answered 403 "The contact must be proved.", nothing
/// read or written.
/// </para>
/// <para>
/// Then one unit of work, in the order of ADR-ARCH-057 decision 5: the contact's code challenge (b), the code
/// verified on it; the caller's account row (e) <c>for update</c>, and the account read again under it; the
/// caller's session (g) last. A wrong, expired or locked code is answered from the challenge alone, the same for
/// any contact (contract.md §4); its count and lock are committed, nothing else.
/// </para>
/// <para>
/// After a correct code, on the account as read under its lock: a contact the account does not hold is answered
/// 204, nothing written but the failure count's return to zero, the code not used, no notice (the maintainer's
/// decision in #277's Scope); the account's last contact is answered 409, the code not used, the account unchanged
/// (BP002-R4). Otherwise the contact is removed, the code used at the instant it was verified, and the "Contact
/// removed" notice recorded to every contact the account held before, the removed one included (BP002-R15); once
/// the unit of work has committed, the notices are sent on the host's stop (ADR-ARCH-066). Two removals at once
/// of an account's two contacts serialize on (e): the second reads one contact and is answered 409
/// (INV-ACCESS-11).
/// </para>
/// <para>Every outcome is logged once by its class, never the contact, the code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class RemoveContactHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    VerifyCodeHandler verifier,
    INotices notices,
    TimeProvider clock,
    ILogger<RemoveContactHandler> logger)
    : SignedInHandler<RemoveContactOutcome>(caller, accounts, sessions)
{
    private Contact? _contact;
    private string? _code;
    private CodeChallenge? _challenge;
    private VerifyCodeOutcome? _verified;

    /// <summary>Removes <paramref name="contact"/> with <paramref name="code"/>.</summary>
    /// <param name="contact">The contact as written; null when missing.</param>
    /// <param name="code">The code as written; null when missing.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<RemoveContactOutcome?> RemoveAsync(string? contact, string? code, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var reading = contacts.Read(contact);
        var codeMalformed = code is not null && !SignInCode.TryParse(code, out _);
        if (reading.IsFailure || codeMalformed)
            return Came(new RemoveContactOutcome.Unusable(reading.IsFailure, codeMalformed));

        if (code is null)
            return Came(new RemoveContactOutcome.NotProved());

        _contact = reading.Value;
        _code = code;
        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is RemoveContactOutcome.Removed)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        _challenge = await challenges.HoldAsync(_contact!, cancellationToken).ConfigureAwait(false);
        _verified = verifier.HandleKeepingReplaced(_challenge, _code);
    }

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<RemoveContactOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _verified switch
        {
            VerifyCodeOutcome.Wrong => new RemoveContactOutcome.Wrong(),
            VerifyCodeOutcome.Expired => new RemoveContactOutcome.Expired(),
            VerifyCodeOutcome.Locked locked => new RemoveContactOutcome.Locked(locked.RetryAt),
            VerifyCodeOutcome.Correct correct => await RemoveAsync(person, correct, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidOperationException("A code came to an outcome the removal does not answer."),
        };

    private async Task<RemoveContactOutcome> RemoveAsync(SignedInPerson person, VerifyCodeOutcome.Correct correct, CancellationToken cancellationToken)
    {
        var contact = _contact!;
        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");

        if (!account.Contacts.Any(held => string.Equals(held.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal)))
            return new RemoveContactOutcome.NotHeld();
        if (account.Contacts.Count == 1)
            return new RemoveContactOutcome.LastContact();

        var heldBefore = account.Contacts.Select(held => held.Contact).ToList();
        var removed = account.RemoveContact(contact, new Actor(person.Account.Value.ToString("D")), clock);
        await Accounts.UpdateAsync(account, cancellationToken).ConfigureAwait(false);

        // At the instant it was verified: waiting for the account's row does not expire it.
        _challenge!.Use(correct.VerifiedAt);

        var at = account.UpdatedAt!.Value;
        await notices.RecordAsync(account.Id, heldBefore, Message.ContactRemoved(removed.Contact, at), at, null, cancellationToken).ConfigureAwait(false);
        return new RemoveContactOutcome.Removed(removed);
    }

    private RemoveContactOutcome Came(RemoveContactOutcome outcome)
    {
        Came(logger, outcome.GetType().Name);
        return outcome;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Removing a contact came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}
