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

namespace SaasBtp.Identity.Features.Recoveries.Request;

/// <summary>
/// Asks a self-service recovery of the caller's account, signed in with a contact it keeps (TSK-6; contract.md
/// §3.2; BP002-R8 to BP002-R10, BP002-R12, BP002-R14, BP002-R15; ADR-ARCH-049 decisions 1 and 2, ADR-ARCH-054
/// decision 2, ADR-ARCH-056 decision 1; #281).
/// </summary>
/// <remarks>
/// <para>
/// One unit of work, in the order of ADR-ARCH-057 decision 5: the new contact's challenge (b), its code verified
/// on it; the requesting contact's wait (c); the caller's account (e) <c>for update</c>, which every other change of
/// the means takes too; then, for a recovery asked, every other session of the account, (f) then (g), ended by the
/// statement that reads the caller's again.
/// </para>
/// <para>
/// The refusals, in contract.md §3.2's order: the pending recovery (the base's, nothing written, and no place taken at
/// the client address); the new contact's code, its failure counted, against the client address too (ADR-ARCH-076); the factor proof a recovery that adds a contact needs while the account keeps its
/// factor (BP002-R8); then the operation's own: a means the account does not hold (422); no contact left (409); the
/// sign-in contact not kept, one the account holds no more included (403, BP002-R9); the new contact held by this
/// account, or by one that has a profile (409, BP002-R14), read without a lock since the same rule is applied again
/// when the recovery takes effect (ADR-ARCH-054 decision 2); the wait (429). None of them uses the code or the proof.
/// </para>
/// <para>
/// A recovery asked suspends what it removes: the pending recovery refuses every change of the means
/// (<see cref="SignedInHandler{TOutcome}.WhileRecoveryPending"/>); a suspended contact signs nobody in
/// (<see cref="SignIn.WithCode.SignInWithCodeHandler"/>).
/// Each contact it removes, and every contact when it removes the factor, is sent the notice with a stop link; any
/// other the one that says how to cancel (ADR-ARCH-049 decision 2, ADR-ARCH-077), once the unit of work has
/// committed, on the host's stop.
/// </para>
/// <para>Every outcome is logged once by its class, never a contact, a code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class RequestRecoveryHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    IRecoveryRepository recoveries,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IFactorStore factors,
    FactorProofs proofs,
    IAccountProfileQueries profiles,
    INotices notices,
    TimeProvider clock,
    ILogger<RequestRecoveryHandler> logger)
    : SignedInHandler<RequestRecoveryOutcome>(caller, accounts, sessions, recoveries)
{
    /// <summary>The item of <c>removes</c> that names the stronger factor (contract.md §3.2).</summary>
    public const string FactorItem = "factor";

    private readonly HashSet<Contact> _removes = [];
    private readonly HashSet<string> _removesAsHeld = new(StringComparer.Ordinal);
    private bool _removesFactor;
    private Contact? _new;
    private string? _code;
    private CodeChallenge? _challenge;
    private VerifyCodeOutcome? _verified;
    private string? _signedInWith;
    private DateTimeOffset? _waitsUntil;
    private bool _requested;

    /// <summary>Asks a recovery that removes <paramref name="removes"/> and adds <paramref name="newContact"/>, if any.</summary>
    /// <param name="removes">The means it removes, as written; null when missing.</param>
    /// <param name="addsContact">Whether the body names a new contact.</param>
    /// <param name="newContact">The new contact as written; null when missing.</param>
    /// <param name="newCode">Its code as written; null when missing.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, or null when the caller's session has ended: nothing written.</returns>
    public async Task<RequestRecoveryOutcome?> RequestAsync(
        IReadOnlyList<string?>? removes,
        bool addsContact,
        string? newContact,
        string? newCode,
        CancellationToken requestAborted,
        CancellationToken hostStopped)
    {
        var unusable = Read(removes, addsContact, newContact, newCode);
        if (unusable is not null)
        {
            Came(logger, nameof(RequestRecoveryOutcome.Unusable));
            return unusable;
        }

        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is RequestRecoveryOutcome.Requested)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override RequestRecoveryOutcome? WhileRecoveryPending { get; } = new RequestRecoveryOutcome.RecoveryPending();

    private RequestRecoveryOutcome.Unusable? Read(IReadOnlyList<string?>? removes, bool addsContact, string? newContact, string? newCode)
    {
        var removesUnusable = removes is null or { Count: 0 };
        foreach (var item in removes ?? [])
        {
            if (string.Equals(item, FactorItem, StringComparison.Ordinal))
            {
                _removesFactor = true;
                continue;
            }

            var reading = contacts.Read(item);
            if (reading.IsSuccess)
                _removes.Add(reading.Value);
            else if (IsE164(item))
                _removesAsHeld.Add(item!);
            else
                removesUnusable = true;
        }

        var (contactUnusable, codeMalformed) = (false, false);
        if (addsContact)
        {
            var reading = contacts.Read(newContact);
            contactUnusable = reading.IsFailure;
            codeMalformed = !SignInCode.TryParse(newCode, out _);
            (_new, _code) = (reading.IsFailure ? null : reading.Value, newCode);
        }

        return removesUnusable || contactUnusable || codeMalformed
            ? new RequestRecoveryOutcome.Unusable(removesUnusable, contactUnusable, codeMalformed)
            : null;
    }

    /// <summary>
    /// Whether <paramref name="text"/> is written as a held phone number is: <c>+</c> then at most 15 digits. A number
    /// the reader refuses may still be held, its country having left the destination list since
    /// (<see cref="ContactReader.Restore"/>): whether it is, is read under the account's row.
    /// </summary>
    private static bool IsE164(string? text) =>
        text is ['+', .. { Length: > 0 and <= 15 } digits] && digits.All(char.IsAsciiDigit);

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        if (_new is not null)
        {
            // Above the limit on code tries per client address, no challenge is held and the code is answered as a
            // lock, where the codes are answered (ADR-ARCH-076 decision 3).
            if (verifier.Admit() is { } refusedUntil)
            {
                _verified = new VerifyCodeOutcome.Locked(refusedUntil);
            }
            else
            {
                _challenge = await challenges.HoldAsync(_new, cancellationToken).ConfigureAwait(false);
                _verified = verifier.HandleKeepingReplaced(_challenge, _code);
                verifier.End();
            }
        }

        _signedInWith = await Sessions.SignedInContactAsync(person, cancellationToken).ConfigureAwait(false);
        if (_signedInWith is not null)
            _waitsUntil = await Recoveries.HoldSelfServiceWaitAsync(_signedInWith, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<RequestRecoveryOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        switch (_verified)
        {
            case VerifyCodeOutcome.Wrong:
                return new RequestRecoveryOutcome.Wrong();
            case VerifyCodeOutcome.Expired:
                return new RequestRecoveryOutcome.Expired();
            case VerifyCodeOutcome.Locked locked:
                return new RequestRecoveryOutcome.Locked(locked.RetryAt);
        }

        var hasFactor = await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is not null;
        ServingProof? proof = null;
        if (_new is not null && hasFactor && !_removesFactor)
        {
            proof = await proofs.FindAsync(person, FactorOperation.RequestRecovery, _new, cancellationToken).ConfigureAwait(false);
            if (proof is null)
                return new RequestRecoveryOutcome.StrongerAuthenticationRequired();
        }

        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");
        var held = account.Contacts.Select(contact => contact.Contact).ToList();
        var removed = held.Where(contact => _removes.Contains(contact) || _removesAsHeld.Contains(contact.Value)).ToList();

        return await RefusalAsync(held, removed, hasFactor, cancellationToken).ConfigureAwait(false)
            ?? await RequestAsync(person, account, held, removed, proof, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The operation's own refusals, in order, or null.</summary>
    private async Task<RequestRecoveryOutcome?> RefusalAsync(
        List<Contact> held, List<Contact> removed, bool hasFactor, CancellationToken cancellationToken)
    {
        if (removed.Count != _removes.Count + _removesAsHeld.Count || (_removesFactor && !hasFactor))
            return new RequestRecoveryOutcome.Unusable(Removes: true, NewContact: false, NewCode: false);
        if (removed.Count == held.Count)
            return new RequestRecoveryOutcome.LeavesNoContact();
        if (!held.Except(removed).Any(kept => string.Equals(kept.NormalizedValue, _signedInWith, StringComparison.Ordinal)))
            return new RequestRecoveryOutcome.ContactNotKept();

        if (_new is not null)
        {
            if (held.Contains(_new))
                return new RequestRecoveryOutcome.NewContactNotUsable();

            var holder = await Accounts.FindByContactAsync(_new, cancellationToken).ConfigureAwait(false);
            if (holder is not null && await profiles.ExistsAsync(holder.Id, cancellationToken).ConfigureAwait(false))
                return new RequestRecoveryOutcome.NewContactNotUsable();
        }

        return _waitsUntil is { } until ? new RequestRecoveryOutcome.Locked(until) : null;
    }

    private async Task<RequestRecoveryOutcome> RequestAsync(
        SignedInPerson person, Account account, List<Contact> held, List<Contact> removed, ServingProof? proof, CancellationToken cancellationToken)
    {
        var recovery = Recovery.RequestSelfService(
            account, removed, _removesFactor, _new, person.Session, _signedInWith, new Actor(person.Account.Value.ToString("D")), clock);
        await Recoveries.AddAsync(recovery, cancellationToken).ConfigureAwait(false);

        // At the instant it was verified: waiting for the account's row does not expire it.
        if (_verified is VerifyCodeOutcome.Correct correct)
            _challenge!.Use(correct.VerifiedAt);
        if (proof is not null)
            await proofs.UseAsync(proof, cancellationToken).ConfigureAwait(false);

        var removals = Removals.Of(removed, _removesFactor);
        var withLink = _removesFactor ? held : removed;
        var cancelOnly = held.Except(withLink).ToList();
        await notices.RecordAsync(
            account.Id, withLink, NoticeContent.RecoveryRequestedWithStopLink(recovery.RequestedAt, recovery.DueAt, removals, _new),
            recovery.RequestedAt, recovery.Id, cancellationToken).ConfigureAwait(false);
        if (cancelOnly.Count > 0)
        {
            await notices.RecordAsync(
                account.Id, cancelOnly, Message.RecoveryRequestedCancelOnly(recovery.RequestedAt, recovery.DueAt, removals, _new),
                recovery.RequestedAt, recovery.Id, cancellationToken).ConfigureAwait(false);
        }

        _requested = true;
        return new RequestRecoveryOutcome.Requested(recovery);
    }

    /// <inheritdoc />
    /// <remarks>A recovery asked ends every other session of the account at once (TSK-6, BP002-AC-38); a refusal ends none.</remarks>
    protected override Task<bool> ConfirmSessionAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _requested ? Sessions.EndOthersAsync(person, cancellationToken) : base.ConfirmSessionAsync(person, cancellationToken);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Asking a recovery came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}
