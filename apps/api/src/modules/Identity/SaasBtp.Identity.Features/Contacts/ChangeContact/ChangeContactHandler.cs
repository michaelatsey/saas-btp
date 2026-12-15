using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Contacts.ChangeContact;

/// <summary>
/// Changes a contact of the caller's account for another, in one operation, with the codes sent to both (TSK-4
/// with TSK-3; contract.md §3.2, "Change a contact"; BP002-AC-25; #277), for an account without a stronger factor; an
/// account with one is refused (#278).
/// </summary>
/// <remarks>
/// <para>
/// The body first, before anything is held (contract.md §3.2's order): a contact that cannot be read, a new
/// contact's code missing, or a code present and not 8 digits, is answered 422 naming every field at fault; then a
/// body without the former contact's code, which no factor proof replaces yet (the factor-proof sub-issue), is
/// answered 403 "The contact must be proved.", nothing read or written.
/// </para>
/// <para>
/// Then one unit of work, in the order of ADR-ARCH-057 decision 5: the two contacts' code challenges (b), in
/// <see cref="ChallengeOrder"/>, one when they are the same contact; the former contact's code verified, then the
/// new contact's only once the former's is correct, so that no code is counted that the answer does not name; the
/// answer that of the first faulty code, <c>former</c> then <c>new</c>, from the challenges alone, the same for any
/// contact (contract.md §4). Only after both codes are
/// correct is the account holding the new contact looked up, for its identifier alone; then (e), the caller's
/// row <c>for update</c> and that account's <c>for share</c>, ascending (<see cref="AccountLocks"/>); then both
/// read again under the locks; then the caller's session (g).
/// </para>
/// <para>
/// After correct codes, on the accounts as read under their locks, in this order: an account that has a stronger
/// factor is refused 403 "Stronger authentication is required.", before the change's own answers, since
/// contract.md §3.2 puts the codes and proofs before them: nothing removed or added, neither code used, no notice,
/// nothing written but the codes' failure counts' return to zero; the factor proof the change then requires, and its
/// acceptance, are #279's (the maintainer's direction on #278). Then (the maintainer's decisions in #277's Scope for
/// the next two): the caller's account does not hold the former contact, 403, a change never
/// being carried out as an addition; it already holds the new contact, or the two are one, 200 with the contacts
/// as they are; each writes nothing but the codes' failure counts' return to zero, neither code used, no notice.
/// The account locked as the new contact's holder still holding it, 409, neither account changed
/// (INV-ACCESS-10); a third account holding it fails, rolled back, as the addition. Otherwise the former contact
/// is removed and the new one added confirmed, in one modification; both codes are used at the instants they were
/// verified, and the "Contact changed" notice recorded to every contact the account held before, the former one
/// included and the new one not (BP002-R15); once the unit of work has committed, the notices are sent on the
/// host's stop (ADR-ARCH-066). A change never lowers the number of contacts (INV-ACCESS-11).
/// </para>
/// <para>Every outcome is logged once by its class, never a contact, a code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class ChangeContactHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    VerifyCodeHandler verifier,
    IFactorStore factors,
    INotices notices,
    TimeProvider clock,
    ILogger<ChangeContactHandler> logger)
    : SignedInHandler<ChangeContactOutcome>(caller, accounts, sessions)
{
    /// <summary>The former contact's code field, as the body names it.</summary>
    public const string FormerCodeField = "former.code";

    /// <summary>The new contact's code field, as the body names it.</summary>
    public const string NewCodeField = "new.code";

    private Contact? _former;
    private Contact? _new;
    private string? _formerCode;
    private string? _newCode;
    private CodeChallenge? _formerChallenge;
    private CodeChallenge? _newChallenge;
    private VerifyCodeOutcome? _formerVerified;
    private VerifyCodeOutcome? _newVerified;
    private AccountId? _holder;

    /// <summary>Changes <paramref name="former"/> for <paramref name="replacement"/> with their codes.</summary>
    /// <param name="former">The contact removed, as written; null when missing.</param>
    /// <param name="formerCode">Its code as written; null when missing.</param>
    /// <param name="replacement">The new contact, as written; null when missing.</param>
    /// <param name="replacementCode">Its code as written; null when missing.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<ChangeContactOutcome?> ChangeAsync(
        string? former, string? formerCode, string? replacement, string? replacementCode, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var formerReading = contacts.Read(former);
        var newReading = contacts.Read(replacement);
        List<string> contactFields = [];
        List<string> codeFields = [];
        if (formerReading.IsFailure)
            contactFields.Add("former.contact");
        if (formerCode is not null && !SignInCode.TryParse(formerCode, out _))
            codeFields.Add(FormerCodeField);
        if (newReading.IsFailure)
            contactFields.Add("new.contact");
        if (!SignInCode.TryParse(replacementCode, out _))
            codeFields.Add(NewCodeField);
        if (contactFields.Count > 0 || codeFields.Count > 0)
            return Came(new ChangeContactOutcome.Unusable(contactFields, codeFields));

        if (formerCode is null)
            return Came(new ChangeContactOutcome.NotProved());

        (_former, _formerCode, _new, _newCode) = (formerReading.Value, formerCode, newReading.Value, replacementCode);
        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is ChangeContactOutcome.Changed)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // (b) for both contacts before (e), in the one order every unit of work holds challenges in.
        Dictionary<string, CodeChallenge> held = new(StringComparer.Ordinal);
        foreach (var contact in ChallengeOrder.Of([_former!, _new!]))
            held[contact.NormalizedValue] = await challenges.HoldAsync(contact, cancellationToken).ConfigureAwait(false);

        _formerChallenge = held[_former!.NormalizedValue];
        _newChallenge = held[_new!.NormalizedValue];
        _formerVerified = verifier.HandleKeepingReplaced(_formerChallenge, _formerCode);

        // The new code is verified only once the former's is correct: the answer names the first faulty code, so a
        // new code verified behind a faulty former one would be counted, and could lock its contact, unanswered.
        // One contact given twice with one code is one entry: verified once, so that a wrong one counts once.
        _newVerified = _formerVerified is not VerifyCodeOutcome.Correct
            ? null
            : ReferenceEquals(_formerChallenge, _newChallenge) && string.Equals(_formerCode, _newCode, StringComparison.Ordinal)
                ? _formerVerified
                : verifier.HandleKeepingReplaced(_newChallenge, _newCode);

        _holder = null;
        if (_formerVerified is VerifyCodeOutcome.Correct && _newVerified is VerifyCodeOutcome.Correct)
            _holder = (await Accounts.FindByContactAsync(_new, cancellationToken).ConfigureAwait(false))?.Id;
    }

    /// <inheritdoc />
    protected override Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        AccountLocks.HoldAsync(Accounts, account, _holder, cancellationToken);

    /// <inheritdoc />
    protected override async Task<ChangeContactOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        if (Fault(_formerVerified, FormerCodeField) is { } formerFault)
            return formerFault;
        if (Fault(_newVerified, NewCodeField) is { } newFault)
            return newFault;

        return await ChangeAsync(
            person, (VerifyCodeOutcome.Correct)_formerVerified!, (VerifyCodeOutcome.Correct)_newVerified!, cancellationToken).ConfigureAwait(false);
    }

    private static ChangeContactOutcome? Fault(VerifyCodeOutcome? verified, string field) =>
        verified switch
        {
            VerifyCodeOutcome.Correct => null,
            VerifyCodeOutcome.Wrong => new ChangeContactOutcome.Wrong(field),
            VerifyCodeOutcome.Expired => new ChangeContactOutcome.Expired(),
            VerifyCodeOutcome.Locked locked => new ChangeContactOutcome.Locked(locked.RetryAt),
            _ => throw new InvalidOperationException("A code came to an outcome the change does not answer."),
        };

    private async Task<ChangeContactOutcome> ChangeAsync(
        SignedInPerson person, VerifyCodeOutcome.Correct formerCorrect, VerifyCodeOutcome.Correct newCorrect, CancellationToken cancellationToken)
    {
        // Read under the caller's row held for update: a registration, which holds it the same way, is either
        // committed and seen here, or waits for this change's end.
        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is not null)
            return new ChangeContactOutcome.StrongerAuthenticationRequired();

        var (former, replacement) = (_former!, _new!);
        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");

        if (!Holds(account, former))
            return new ChangeContactOutcome.NotProved();
        if (Holds(account, replacement))
            return new ChangeContactOutcome.Unchanged(account);

        var holder = await Accounts.FindByContactAsync(replacement, cancellationToken).ConfigureAwait(false);
        if (holder is not null && holder.Id == _holder)
            return new ChangeContactOutcome.BelongsToAnother();
        if (holder is not null)
        {
            MovedWhileLocking(logger);
            throw new InvalidOperationException("The new contact moved to another account while the change locked the one that held it.");
        }

        var heldBefore = account.Contacts.Select(held => held.Contact).ToList();
        var removed = account.Contacts.First(held => string.Equals(held.Contact.NormalizedValue, former.NormalizedValue, StringComparison.Ordinal));
        account.ChangeContact(former, replacement, new Actor(person.Account.Value.ToString("D")), clock);
        await Accounts.UpdateAsync(account, cancellationToken).ConfigureAwait(false);

        // At the instants they were verified: waiting for the account's row does not expire them.
        _formerChallenge!.Use(formerCorrect.VerifiedAt);
        _newChallenge!.Use(newCorrect.VerifiedAt);

        var at = account.UpdatedAt!.Value;
        await notices.RecordAsync(account.Id, heldBefore, Message.ContactChanged(removed.Contact, at), at, null, cancellationToken).ConfigureAwait(false);
        return new ChangeContactOutcome.Changed(account);
    }

    private static bool Holds(Account account, Contact contact) =>
        account.Contacts.Any(held => string.Equals(held.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal));

    private ChangeContactOutcome Came(ChangeContactOutcome outcome)
    {
        Came(logger, outcome.GetType().Name);
        return outcome;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Changing a contact came to {Class}")]
    private static partial void Came(ILogger logger, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Changing a contact failed: the new contact moved to another account meanwhile")]
    private static partial void MovedWhileLocking(ILogger logger);
}
