using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Contacts.RemoveContact;

/// <summary>
/// Removes a contact from the caller's account with the code sent to it, or, when the account has a stronger factor,
/// with a proof of it for this removal (TSK-4; contract.md §3.2, "Remove a contact"; BP002-AC-26 to BP002-AC-28,
/// BP002-AC-31, BP002-AC-35; INV-ACCESS-11; #277, #279).
/// </summary>
/// <remarks>
/// <para>
/// The body first, before anything is held (contract.md §3.2's order): a contact that cannot be read, or a code
/// present and not 8 digits, is answered 422 naming the field at fault, nothing read or written.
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
/// <para>
/// A request without a code holds no challenge: under the caller's account row held <c>for update</c>, the account
/// must have a stronger factor and the caller's session a proof of it for <c>removeContact</c> and this contact,
/// that serves now with no lock of the factor running (<see cref="FactorProofs"/>); otherwise it is answered 403
/// "The contact must be proved.", nothing written (BP002-AC-35: a proof for another operation or another contact does
/// not serve). With one, the answers are those of a correct code, the proof used only when the contact is removed. A
/// request with a code uses no proof.
/// </para>
/// <para>
/// While a recovery of the account is pending, 409, before the code or the proof is read, a request without a code
/// included (BP002-R12, contract.md §3.2's order): the base refuses it (<see cref="SignedInHandler{TOutcome}"/>).
/// </para>
/// <para>
/// A phone number whose country has left the destination list (#470): <see cref="ContactReader.Read"/> refuses it,
/// but the account may still hold it, recorded before. When the code is absent or well formed, it is then read with
/// <see cref="ContactReader.ReadHeld"/> and removed as any held contact, with its code or a factor proof. One the
/// account does not hold is answered the 422 <see cref="ContactReader.Read"/>'s refusal gives: read with no lock first
/// in the unit of work, before the pending recovery and before its challenge is held or a code verified
/// (<see cref="RefusedByBodyAsync"/>), then again under the account's row, before the code's answer; that second
/// refusal, reached only when the account lost the contact meanwhile, rolls back the code's count.
/// </para>
/// <para>Every outcome is logged once by its class, never the contact, the code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class RemoveContactHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    IRecoveryRepository recoveries,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IFactorStore factors,
    FactorProofs proofs,
    INotices notices,
    TimeProvider clock,
    ILogger<RemoveContactHandler> logger)
    : SignedInHandler<RemoveContactOutcome>(caller, accounts, sessions, recoveries)
{
    private Contact? _contact;
    private bool _heldOnly;
    private string? _code;
    private CodeChallenge? _challenge;
    private VerifyCodeOutcome? _verified;

    /// <summary>Removes <paramref name="contact"/> with <paramref name="code"/>, or with a factor proof when it is null.</summary>
    /// <param name="contact">The contact as written; null when missing.</param>
    /// <param name="code">The code as written; null when missing, a factor proof then required.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<RemoveContactOutcome?> RemoveAsync(string? contact, string? code, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var reading = contacts.Read(contact);
        var codeMalformed = code is not null && !SignInCode.TryParse(code, out _);

        // A number off the list may be held: whether it is, is read in the unit of work.
        _heldOnly = reading.IsFailure && !codeMalformed;
        if (_heldOnly)
            reading = contacts.ReadHeld(contact);
        if (reading.IsFailure || codeMalformed)
            return Came(new RemoveContactOutcome.Unusable(reading.IsFailure, codeMalformed));

        _contact = reading.Value;
        _code = code;
        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is RemoveContactOutcome.Removed)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override RemoveContactOutcome WhileRecoveryPending { get; } = new RemoveContactOutcome.RecoveryPending();

    /// <inheritdoc />
    protected override async Task<RemoveContactOutcome?> RefusedByBodyAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _heldOnly && !await HeldContacts.HoldsAsync(Accounts, person.Account, _contact!, cancellationToken).ConfigureAwait(false)
            ? NotUsable
            : null;

    /// <inheritdoc />
    protected override bool WritesNothing(RemoveContactOutcome outcome) => outcome is RemoveContactOutcome.Unusable;

    /// <summary>The 422 of a contact that cannot be read, nothing else at fault.</summary>
    private static RemoveContactOutcome NotUsable => new RemoveContactOutcome.Unusable(true, false);

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Without a code nothing proves the contact: holding its challenge would create the row of a contact that
        // never asked for a code.
        if (_code is null)
            return;

        // Above the limit on code tries per client address, no challenge is held and the code is answered as a
        // lock, where the codes are answered (ADR-ARCH-076 decision 3).
        if (verifier.Admit() is { } refusedUntil)
        {
            _verified = new VerifyCodeOutcome.Locked(refusedUntil);
            return;
        }

        _challenge = await challenges.HoldAsync(_contact!, cancellationToken).ConfigureAwait(false);
        _verified = verifier.HandleKeepingReplaced(_challenge, _code);
        verifier.End();
    }

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<RemoveContactOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Lost since the reading with no lock: answered as one the account never held, before the code's answer.
        if (_heldOnly && !await HeldContacts.HoldsUnderRowAsync(Accounts, person.Account, _contact!, cancellationToken).ConfigureAwait(false))
            return NotUsable;

        if (_code is null)
            return await RemoveWithProofAsync(person, cancellationToken).ConfigureAwait(false);

        return _verified switch
        {
            VerifyCodeOutcome.Wrong => new RemoveContactOutcome.Wrong(),
            VerifyCodeOutcome.Expired => new RemoveContactOutcome.Expired(),
            VerifyCodeOutcome.Locked locked => new RemoveContactOutcome.Locked(locked.RetryAt),
            VerifyCodeOutcome.Correct correct => await RemoveAsync(person, correct, null, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidOperationException("A code came to an outcome the removal does not answer."),
        };
    }

    private async Task<RemoveContactOutcome> RemoveWithProofAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Under the caller's row held for update: a proof, a registration or another removal, which hold it the same
        // way, is either committed and seen here, or waits for this removal's end.
        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is null)
            return new RemoveContactOutcome.NotProved();

        var proof = await proofs.FindAsync(person, FactorOperation.RemoveContact, _contact!, cancellationToken).ConfigureAwait(false);
        return proof is null
            ? new RemoveContactOutcome.NotProved()
            : await RemoveAsync(person, null, proof, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RemoveContactOutcome> RemoveAsync(
        SignedInPerson person, VerifyCodeOutcome.Correct? correct, ServingProof? proof, CancellationToken cancellationToken)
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
        if (correct is not null)
            _challenge!.Use(correct.VerifiedAt);
        if (proof is not null)
            await proofs.UseAsync(proof, cancellationToken).ConfigureAwait(false);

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
