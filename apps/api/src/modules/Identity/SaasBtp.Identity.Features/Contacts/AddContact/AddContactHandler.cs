using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Contacts.AddContact;

/// <summary>
/// Adds a contact to the caller's account with the code sent to it (TSK-3; contract.md §3.2, "Add a contact";
/// BP002-AC-03, BP002-AC-22, BP002-AC-24; #276), for an account without a stronger factor.
/// </summary>
/// <remarks>
/// <para>
/// One unit of work, in the order of ADR-ARCH-057 decision 5 as a sign-in places it: the contact's code
/// challenge (b), the code verified on it; only after a correct code, the account that holds the contact
/// looked up without a lock, for its identifier alone; then (e), the caller's row <c>for update</c> and, when
/// another account held the contact, that account's row <c>for share</c>, in ascending order of identifier;
/// then both read again under those locks and the decision taken on that second reading; then the caller's
/// session, (g). A wrong, expired or locked code is answered from the challenge alone, before any account but
/// the caller's is read, so the answer is the same whether or not another account holds the contact
/// (contract.md §4, ADR-ARCH-057 decision 11); its count and lock are committed, nothing else.
/// </para>
/// <para>
/// After a correct code: the caller's own account holding the contact is answered 201 with it, the code not
/// used and nothing written but the failure count's return to zero (the maintainer's direction on #276;
/// contract.md §3.1, "an answer that performs nothing does not use it"); the account locked as its holder
/// still holding it is answered 409, the code not used, neither account changed (INV-ACCESS-10); a third
/// account holding it (it moved while the rows were locked) fails, rolled back, as the sign-in answers the
/// same race. Otherwise the contact is added, confirmed, the code used at the instant it was verified, and
/// the "Contact added" notice recorded to every contact the account held before (BP002-R15); once the unit
/// of work has committed, the notices are sent on the host's stop (ADR-ARCH-066).
/// </para>
/// <para>Every outcome is logged once by its class, never the contact, the code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class AddContactHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    VerifyCodeHandler verifier,
    INotices notices,
    TimeProvider clock,
    ILogger<AddContactHandler> logger)
    : SignedInHandler<AddContactOutcome>(caller, accounts, sessions)
{
    private Contact? _contact;
    private string? _code;
    private CodeChallenge? _challenge;
    private VerifyCodeOutcome? _verified;
    private AccountId? _holder;

    /// <summary>Adds <paramref name="contact"/> with <paramref name="code"/>.</summary>
    /// <param name="contact">The contact as written; null when missing.</param>
    /// <param name="code">The code as written; null when missing.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<AddContactOutcome?> AddAsync(string? contact, string? code, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        // An unreadable contact received no code, and a malformed code reaches no challenge, not even to hold
        // it: holding creates the row of a contact that never asked for a code (as SignInWithCodeHandler).
        var reading = contacts.Read(contact);
        if (reading.IsFailure || !SignInCode.TryParse(code, out _))
        {
            Came(logger, nameof(AddContactOutcome.Wrong));
            return new AddContactOutcome.Wrong();
        }

        _contact = reading.Value;
        _code = code;
        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is AddContactOutcome.Added)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        _challenge = await challenges.HoldAsync(_contact!, cancellationToken).ConfigureAwait(false);
        _verified = verifier.HandleKeepingReplaced(_challenge, _code);
        _holder = null;
        if (_verified is VerifyCodeOutcome.Correct)
            _holder = (await Accounts.FindByContactAsync(_contact!, cancellationToken).ConfigureAwait(false))?.Id;
    }

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken)
    {
        if (_holder is not { } holder || holder == account)
            return await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

        // Ascending order of identifier, as PostgreSQL orders uuid: byte-wise, in RFC 9562's order.
        if (Compare(holder, account) < 0)
        {
            await Accounts.HoldAsync(holder, cancellationToken).ConfigureAwait(false);
            return await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);
        }

        var exists = await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);
        await Accounts.HoldAsync(holder, cancellationToken).ConfigureAwait(false);
        return exists;
    }

    /// <inheritdoc />
    protected override async Task<AddContactOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        switch (_verified)
        {
            case VerifyCodeOutcome.Wrong:
                return new AddContactOutcome.Wrong();

            case VerifyCodeOutcome.Expired:
                return new AddContactOutcome.Expired();

            case VerifyCodeOutcome.Locked locked:
                return new AddContactOutcome.Locked(locked.RetryAt);

            case VerifyCodeOutcome.Correct correct:
                return await AddAsync(person, correct, cancellationToken).ConfigureAwait(false);

            default:
                throw new InvalidOperationException("A code came to an outcome the addition does not answer.");
        }
    }

    private async Task<AddContactOutcome> AddAsync(SignedInPerson person, VerifyCodeOutcome.Correct correct, CancellationToken cancellationToken)
    {
        var contact = _contact!;
        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");

        var held = account.Contacts.FirstOrDefault(
            existing => string.Equals(existing.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal));
        if (held is not null)
            return new AddContactOutcome.AlreadyHeld(held);

        var holder = await Accounts.FindByContactAsync(contact, cancellationToken).ConfigureAwait(false);
        if (holder is not null && holder.Id == _holder)
            return new AddContactOutcome.BelongsToAnother();
        if (holder is not null)
        {
            MovedWhileLocking(logger);
            throw new InvalidOperationException("The contact moved to another account while the addition locked the one that held it.");
        }

        var heldBefore = account.Contacts.Select(existing => existing.Contact).ToList();
        account.AddContact(contact, new Actor(person.Account.Value.ToString("D")), clock);
        await Accounts.UpdateAsync(account, cancellationToken).ConfigureAwait(false);

        // At the instant it was verified: waiting for the account's row does not expire it.
        _challenge!.Use(correct.VerifiedAt);

        var added = account.Contacts[^1];
        await notices.RecordAsync(
            account.Id, heldBefore, Message.ContactAdded(contact, added.ConfirmedAt), added.ConfirmedAt, null, cancellationToken).ConfigureAwait(false);
        return new AddContactOutcome.Added(added);
    }

    private static int Compare(AccountId x, AccountId y) =>
        x.Value.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(y.Value.ToByteArray(bigEndian: true));

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Adding a contact came to {Class}")]
    private static partial void Came(ILogger logger, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Adding a contact failed: the contact moved to another account meanwhile")]
    private static partial void MovedWhileLocking(ILogger logger);
}
