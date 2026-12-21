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

namespace SaasBtp.Identity.Features.Contacts.ChangeContact;

/// <summary>
/// Changes a contact of the caller's account for another, in one operation, with the codes sent to both (TSK-4
/// with TSK-3; contract.md §3.2, "Change a contact"; BP002-AC-25; #277); an account with a stronger factor changes
/// one only with one proof of it for this change, which serves both the addition and the removal (BP002-R7; #278,
/// #279).
/// </summary>
/// <remarks>
/// <para>
/// The body first, before anything is held (contract.md §3.2's order): a contact that cannot be read, a new
/// contact's code missing, or a code present and not 8 digits, is answered 422 naming every field at fault, nothing
/// read or written. The former contact's code may be missing: a factor proof then proves the removal.
/// </para>
/// <para>
/// Then one unit of work, in the order of ADR-ARCH-057 decision 5: the code challenges (b) of the contacts whose
/// code is given, in <see cref="ChallengeOrder"/>, one when they are the same contact; the former contact's code
/// verified when given, then the new contact's only once the former's is correct or absent, so that no code is
/// counted that the answer does not name; the
/// answer that of the first faulty code, <c>former</c> then <c>new</c>, from the challenges alone, the same for any
/// contact (contract.md §4). Only after both codes are
/// correct is the account holding the new contact looked up, for its identifier alone; then (e), the caller's
/// row <c>for update</c> and that account's <c>for share</c>, ascending (<see cref="AccountLocks"/>); then both
/// read again under the locks; then the caller's session (g).
/// </para>
/// <para>
/// After correct codes, on the accounts as read under their locks, in this order, before the change's own answers,
/// since contract.md §3.2 puts the codes and proofs before them: an account that has a stronger factor needs one
/// proof of it, of the caller's session, for <c>changeContact</c> whose target is the new contact, that serves now
/// with no lock of the factor running (<see cref="FactorProofs"/>); without one it is refused 403 "Stronger
/// authentication is required.", whether or not the former contact's code is given (an <c>addContact</c> proof, or a
/// <c>changeContact</c> proof for another contact, does not serve); with one, the former contact's code is not
/// needed. An account without a factor needs the former contact's code: without it, 403 "The contact must be
/// proved.". Each refusal writes nothing but the codes' failure counts' return to zero, no code used, no notice (the
/// maintainer's direction on #278). Then (the maintainer's decisions in #277's Scope for
/// the next two): the caller's account does not hold the former contact, 403, a change never
/// being carried out as an addition; it already holds the new contact, or the two are one, 200 with the contacts
/// as they are; each writes nothing but the codes' failure counts' return to zero, neither code used, no notice.
/// Another account holding the new contact under those locks, whether or not it is the one locked, 409, neither
/// account changed (INV-ACCESS-10): a recovery's effect passes a contact without its challenge (#282), and one that
/// does so after that reading is met by the contacts' unique key when the change is written
/// (<see cref="ContactTakenException"/>): the same 409, everything rolled back, as the addition. Otherwise the former contact
/// is removed and the new one added confirmed, in one modification; the codes given are used at the instants they
/// were verified and the proof, if any, used, and the "Contact changed" notice recorded to every contact the account held before, the former one
/// included and the new one not (BP002-R15); once the unit of work has committed, the notices are sent on the
/// host's stop (ADR-ARCH-066). A change never lowers the number of contacts (INV-ACCESS-11).
/// </para>
/// <para>
/// While a recovery of the account is pending, 409, before a code or a proof is read, a request without the former
/// contact's code included (BP002-R12, contract.md §3.2's order): the base refuses it
/// (<see cref="SignedInHandler{TOutcome}"/>).
/// </para>
/// <para>
/// A former phone number whose country has left the destination list (#470): <see cref="ContactReader.Read"/> refuses
/// it, but the account may still hold it, recorded before. When every other field is usable, it is then read with
/// <see cref="ContactReader.ReadHeld"/> and replaced as any held former contact, with its code or a factor proof. One
/// the account does not hold is answered the 422 naming <c>former.contact</c>, as <see cref="ContactReader.Read"/>'s
/// refusal: read with no lock first in the unit of work, before the pending recovery and before any challenge is held
/// or code verified (<see cref="RefusedByBodyAsync"/>), then again under the rows, before the codes' answers; that
/// second refusal, reached only when the account lost the contact meanwhile, rolls back the codes' counts. The new
/// contact is read with <see cref="ContactReader.Read"/> alone: a new number must be on the list.
/// </para>
/// <para>Every outcome is logged once by its class, never a contact, a code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class ChangeContactHandler(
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
    ILogger<ChangeContactHandler> logger)
    : SignedInHandler<ChangeContactOutcome>(caller, accounts, sessions, recoveries)
{
    /// <summary>The former contact's code field, as the body names it.</summary>
    public const string FormerCodeField = "former.code";

    /// <summary>The new contact's code field, as the body names it.</summary>
    public const string NewCodeField = "new.code";

    private Contact? _former;
    private bool _formerHeldOnly;
    private Contact? _new;
    private string? _formerCode;
    private string? _newCode;
    private CodeChallenge? _formerChallenge;
    private CodeChallenge? _newChallenge;
    private VerifyCodeOutcome? _formerVerified;
    private VerifyCodeOutcome? _newVerified;
    private AccountId? _holder;
    private bool _unproved;

    /// <summary>Changes <paramref name="former"/> for <paramref name="replacement"/> with their codes.</summary>
    /// <param name="former">The contact removed, as written; null when missing.</param>
    /// <param name="formerCode">Its code as written; null when missing, a factor proof then required.</param>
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
        var formerCodeMalformed = formerCode is not null && !SignInCode.TryParse(formerCode, out _);
        var newCodeMalformed = !SignInCode.TryParse(replacementCode, out _);

        // A former number off the list may be held: whether it is, is read in the unit of work.
        _formerHeldOnly = formerReading.IsFailure && !formerCodeMalformed && newReading.IsSuccess && !newCodeMalformed;
        if (_formerHeldOnly)
            formerReading = contacts.ReadHeld(former);

        List<string> contactFields = [];
        List<string> codeFields = [];
        if (formerReading.IsFailure)
            contactFields.Add("former.contact");
        if (formerCodeMalformed)
            codeFields.Add(FormerCodeField);
        if (newReading.IsFailure)
            contactFields.Add("new.contact");
        if (newCodeMalformed)
            codeFields.Add(NewCodeField);
        if (contactFields.Count > 0 || codeFields.Count > 0)
            return Came(new ChangeContactOutcome.Unusable(contactFields, codeFields));

        (_former, _formerCode, _new, _newCode) = (formerReading.Value, formerCode, newReading.Value, replacementCode);
        ChangeContactOutcome? outcome;
        try
        {
            outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        }
        catch (ContactTakenException)
        {
            outcome = new ChangeContactOutcome.BelongsToAnother();
        }

        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is ChangeContactOutcome.Changed)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override ChangeContactOutcome WhileRecoveryPending { get; } = new ChangeContactOutcome.RecoveryPending();

    /// <inheritdoc />
    protected override async Task<ChangeContactOutcome?> RefusedByBodyAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _formerHeldOnly && !await HeldContacts.HoldsAsync(Accounts, person.Account, _former!, cancellationToken).ConfigureAwait(false)
            ? FormerNotUsable
            : null;

    /// <inheritdoc />
    protected override bool WritesNothing(ChangeContactOutcome outcome) => outcome is ChangeContactOutcome.Unusable;

    /// <summary>The 422 of a former contact that cannot be read, nothing else at fault.</summary>
    private static ChangeContactOutcome FormerNotUsable => new ChangeContactOutcome.Unusable(["former.contact"], []);

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // (b) for the contacts whose code is given before (e), in the one order every unit of work holds challenges
        // in. Without its code the former contact is not held: holding would create the row of a contact that never
        // asked for a code.
        // Without the former contact's code and without a factor, nothing can prove the change: refused as the
        // contract orders it, before any code is verified and with no challenge held. Read with no lock, as a
        // refusal only: when a factor exists, the change goes on and reads it again under the account's row.
        _unproved = _formerCode is null && await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is null;
        if (_unproved)
            return;

        // Above the limit on code tries per client address, neither challenge is held and the first code is answered
        // as a lock, where the codes are answered (ADR-ARCH-076 decision 3).
        _holder = null;
        if (verifier.Admit() is { } refusedUntil)
        {
            _formerVerified = _formerCode is null ? null : new VerifyCodeOutcome.Locked(refusedUntil);
            _newVerified = new VerifyCodeOutcome.Locked(refusedUntil);
            return;
        }

        Dictionary<string, CodeChallenge> held = new(StringComparer.Ordinal);
        Contact[] proved = _formerCode is null ? [_new!] : [_former!, _new!];
        foreach (var contact in ChallengeOrder.Of(proved))
            held[contact.NormalizedValue] = await challenges.HoldAsync(contact, cancellationToken).ConfigureAwait(false);

        _formerChallenge = _formerCode is null ? null : held[_former!.NormalizedValue];
        _newChallenge = held[_new!.NormalizedValue];
        _formerVerified = _formerChallenge is null ? null : verifier.HandleKeepingReplaced(_formerChallenge, _formerCode);

        // The new code is verified only once the former's is correct or absent: the answer names the first faulty
        // code, so a new code verified behind a faulty former one would be counted, and could lock its contact,
        // unanswered. One contact given twice with one code is one entry: verified once, so that a wrong one counts
        // once.
        _newVerified = _formerVerified is not null and not VerifyCodeOutcome.Correct
            ? null
            : ReferenceEquals(_formerChallenge, _newChallenge) && string.Equals(_formerCode, _newCode, StringComparison.Ordinal)
                ? _formerVerified
                : verifier.HandleKeepingReplaced(_newChallenge, _newCode);
        verifier.End();

        _holder = null;
        if (_formerVerified is null or VerifyCodeOutcome.Correct && _newVerified is VerifyCodeOutcome.Correct)
            _holder = (await Accounts.FindByContactAsync(_new, cancellationToken).ConfigureAwait(false))?.Id;
    }

    /// <inheritdoc />
    protected override Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        AccountLocks.HoldAsync(Accounts, account, _holder, cancellationToken);

    /// <inheritdoc />
    protected override async Task<ChangeContactOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Lost since the reading with no lock: answered as one the account never held, before the codes' answers.
        if (_formerHeldOnly && !await HeldContacts.HoldsUnderRowAsync(Accounts, person.Account, _former!, cancellationToken).ConfigureAwait(false))
            return FormerNotUsable;

        if (_unproved)
            return new ChangeContactOutcome.NotProved();
        if (_formerVerified is not null && Fault(_formerVerified, FormerCodeField) is { } formerFault)
            return formerFault;
        if (Fault(_newVerified, NewCodeField) is { } newFault)
            return newFault;

        return await ChangeAsync(
            person, _formerVerified as VerifyCodeOutcome.Correct, (VerifyCodeOutcome.Correct)_newVerified!, cancellationToken).ConfigureAwait(false);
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
        SignedInPerson person, VerifyCodeOutcome.Correct? formerCorrect, VerifyCodeOutcome.Correct newCorrect, CancellationToken cancellationToken)
    {
        var (former, replacement) = (_former!, _new!);

        // Read under the caller's row held for update: a registration or a proof, which hold it the same way, is
        // either committed and seen here, or waits for this change's end.
        ServingProof? proof = null;
        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is not null)
        {
            proof = await proofs.FindAsync(person, FactorOperation.ChangeContact, replacement, cancellationToken).ConfigureAwait(false);
            if (proof is null)
                return new ChangeContactOutcome.StrongerAuthenticationRequired();
        }
        else if (formerCorrect is null)
        {
            return new ChangeContactOutcome.NotProved();
        }

        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");

        if (!Holds(account, former))
            return new ChangeContactOutcome.NotProved();
        if (Holds(account, replacement))
            return new ChangeContactOutcome.Unchanged(account);

        if (await Accounts.FindByContactAsync(replacement, cancellationToken).ConfigureAwait(false) is not null)
            return new ChangeContactOutcome.BelongsToAnother();

        var heldBefore = account.Contacts.Select(held => held.Contact).ToList();
        var removed = account.Contacts.First(held => string.Equals(held.Contact.NormalizedValue, former.NormalizedValue, StringComparison.Ordinal));
        account.ChangeContact(former, replacement, new Actor(person.Account.Value.ToString("D")), clock);
        await Accounts.UpdateAsync(account, cancellationToken).ConfigureAwait(false);

        // At the instants they were verified: waiting for the account's row does not expire them.
        if (formerCorrect is not null)
            _formerChallenge!.Use(formerCorrect.VerifiedAt);
        _newChallenge!.Use(newCorrect.VerifiedAt);
        if (proof is not null)
            await proofs.UseAsync(proof, cancellationToken).ConfigureAwait(false);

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
}
