using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.SignIn.WithCode;

/// <summary>
/// Signs a person in with a contact and the code sent to it, or creates their account once they confirm
/// (TSK-2; contract.md §3.1; ADR-ARCH-059 decision 4).
/// </summary>
/// <remarks>
/// <para>
/// It runs in its caller's unit of work, the authorization request's, in the lock order of ADR-ARCH-057
/// decision 5 as ADR-ARCH-059 decision 4 places the sign-in: the contact's challenge (b), the code
/// verified on it, and only after a correct code the account looked up and its row (e). A wrong, expired or
/// locked answer comes from the challenge alone, so it is the same whether or not an account holds the
/// contact (BP002-R2, ADR-ARCH-042 decision 3).
/// </para>
/// <para>
/// The caller writes what it changed, after every answer: a wrong code's count and a lock are changes of
/// the challenge (<see cref="ICodeChallengeRepository"/>). Only an account it creates is written here
/// (<see cref="ISignInAccountStore"/>), since only the write tells whether the contact is still free.
/// </para>
/// <para>
/// The account found is decided on only under its row's lock, where the contact is looked up again: it may
/// have left the account since. Two creations confirmed at once serialize on the challenge, so the second
/// finds the code used (contract.md §5, INV-ACCESS-10).
/// </para>
/// <para>
/// A recovery's effect passes a contact without its challenge (ADR-ARCH-054 decision 3). When it gives the contact to
/// another account before the row of the one found is held, or before the one created is written, the contact is looked
/// up again and the person signed in to the account that now holds it, nothing of the creation left (contract.md §3.1;
/// #482). The code is verified once, before, and used once. The row of an account that no longer holds the contact is let
/// go first, so that two are never taken against their order, (e).
/// </para>
/// <para>
/// A contact a pending recovery suspends signs nobody in (BP002-R10). The recovery is read only then, under the account's
/// row, which a request, a stop, a cancel and an effect hold <c>for update</c>: no sign-in passes one it did not see.
/// </para>
/// <para>Every outcome is logged once by its class, never the contact, the code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class SignInWithCodeHandler(
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IAccountRepository accounts,
    ISignInAccountStore store,
    IRecoveryRepository recoveries,
    TimeProvider clock,
    ILogger<SignInWithCodeHandler> logger)
{
    /// <summary>How many times the account is looked for, as often as a recovery's effect tries.</summary>
    private const int Attempts = 3;

    /// <summary>Signs in with <paramref name="contact"/> and <paramref name="code"/>, whichever code was sent last.</summary>
    /// <param name="contact">The contact as entered.</param>
    /// <param name="code">The code as entered.</param>
    /// <param name="answer">The person's answer to the creation question, when it was asked.</param>
    /// <param name="cancellationToken">Cancels the sign-in.</param>
    /// <returns>What the code comes to.</returns>
    public Task<SignInWithCodeOutcome> HandleAsync(
        string? contact, string? code, CreationAnswer answer, CancellationToken cancellationToken = default) =>
        HandleAsync(contact, code, answer, null, cancellationToken);

    /// <summary>Signs in with <paramref name="contact"/> and <paramref name="code"/>.</summary>
    /// <param name="contact">The contact as entered.</param>
    /// <param name="code">The code as entered.</param>
    /// <param name="answer">The person's answer to the creation question, when it was asked.</param>
    /// <param name="issuedAt">
    /// The sending instant of the code the caller's flow was issued for (the sign-in pages always give
    /// it, #318): when the challenge's live code was sent at another instant (a later code, or the code
    /// withdrawn), the code is neither verified nor counted, and the answer is the lock's when the contact
    /// is locked, an expired or replaced code otherwise. Null skips the check.
    /// </param>
    /// <param name="cancellationToken">Cancels the sign-in.</param>
    /// <returns>What the code comes to.</returns>
    /// <exception cref="InvalidOperationException">
    /// The contact changed hands at each of <see cref="Attempts"/> lookups: the caller's unit of work rolls back, the
    /// code stays unused and the person enters it again (contract.md §5, "A lost answer").
    /// </exception>
    public async Task<SignInWithCodeOutcome> HandleAsync(
        string? contact, string? code, CreationAnswer answer, DateTimeOffset? issuedAt, CancellationToken cancellationToken = default)
    {
        var outcome = await SignInAsync(contact, code, answer, issuedAt, cancellationToken).ConfigureAwait(false);
        Came(logger, outcome.GetType().Name);
        return outcome;
    }

    private async Task<SignInWithCodeOutcome> SignInAsync(
        string? text, string? code, CreationAnswer answer, DateTimeOffset? issuedAt, CancellationToken cancellationToken)
    {
        // An unreadable contact received no code, so no code entered for it is right.
        var reading = contacts.Read(text);
        if (reading.IsFailure)
            return new SignInWithCodeOutcome.Wrong();

        // Nor does a malformed code reach the challenge (VerifyCodeHandler), not even to hold it: holding
        // creates the row of a contact that never asked for a code.
        if (!SignInCode.TryParse(code, out _))
            return new SignInWithCodeOutcome.Wrong();

        // Above the limit on code tries per client address, nothing is held, verified or counted, and the answer
        // is the lock's, the same for every contact (ADR-ARCH-076 decision 3).
        if (verifier.Admit() is { } refusedUntil)
            return new SignInWithCodeOutcome.Locked(refusedUntil);

        var contact = reading.Value;
        var challenge = await challenges.HoldAsync(contact, cancellationToken).ConfigureAwait(false);
        if (issuedAt is { } issued && !IsIssuance(challenge.Live, issued))
        {
            // No code is verified: the place goes back to the address at once.
            verifier.End();
            var now = clock.GetUtcNow();
            return challenge.LockedUntil is { } until && now < until
                ? new SignInWithCodeOutcome.Locked(until)
                : new SignInWithCodeOutcome.Expired();
        }

        var verified = verifier.Handle(challenge, code);
        verifier.End();
        switch (verified)
        {
            case VerifyCodeOutcome.Wrong:
                return new SignInWithCodeOutcome.Wrong();

            case VerifyCodeOutcome.Expired:
                return new SignInWithCodeOutcome.Expired();

            case VerifyCodeOutcome.Locked locked:
                return new SignInWithCodeOutcome.Locked(locked.RetryAt);

            case VerifyCodeOutcome.Correct when answer is CreationAnswer.Decline:
                return new SignInWithCodeOutcome.Declined();

            case VerifyCodeOutcome.Correct correct:
                var (account, created) = await AccountAsync(contact, answer is CreationAnswer.Confirm, cancellationToken).ConfigureAwait(false);
                if (account is null)
                    return new SignInWithCodeOutcome.CreationRequired();
                if (!created && await IsSuspendedAsync(account, contact, cancellationToken).ConfigureAwait(false))
                    return new SignInWithCodeOutcome.Suspended();

                // At the instant it was verified: waiting for the account's row does not expire it.
                challenge.Use(correct.VerifiedAt);
                return new SignInWithCodeOutcome.SignedIn(account.Id, contact, created);

            default:
                throw new InvalidOperationException("A code came to an outcome the sign-in does not answer.");
        }
    }

    /// <summary>Whether <paramref name="live"/> was sent at <paramref name="issuedAt"/>, compared in whole microseconds, the database's precision.</summary>
    private static bool IsIssuance(LiveCode? live, DateTimeOffset issuedAt) =>
        live is not null && Microseconds(live.SentAt) == Microseconds(issuedAt);

    private static long Microseconds(DateTimeOffset instant) => instant.UtcTicks / TimeSpan.TicksPerMicrosecond;

    private async Task<bool> IsSuspendedAsync(Account account, Contact contact, CancellationToken cancellationToken) =>
        await recoveries.PendingAsync(account.Id, cancellationToken).ConfigureAwait(false) is { } pending
        && pending.RemovedContacts.Contains(contact);

    /// <summary>
    /// The account to sign in to: the one that holds the contact, its row held, or the one created when none does and
    /// <paramref name="confirmed"/>; null when none does and the creation is not confirmed.
    /// </summary>
    private async Task<(Account? Account, bool Created)> AccountAsync(Contact contact, bool confirmed, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var found = await accounts.FindByContactAsync(contact, cancellationToken).ConfigureAwait(false);
            if (found is not null)
            {
                // Ended since: no row is held, and the contact may be another account's.
                if (!await store.HoldAsync(found.Id, cancellationToken).ConfigureAwait(false))
                    continue;

                var holder = await accounts.FindByContactAsync(contact, cancellationToken).ConfigureAwait(false);
                if (holder?.Id == found.Id)
                    return (holder, false);
                if (holder is not null)
                {
                    await store.LetGoAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }

            if (!confirmed)
                return (null, false);

            // Nobody is signed in yet: the person has no identifier before this account's.
            var account = Account.Create(contact, Actor.Anonymous, clock);
            if (await store.TryCreateAsync(account, cancellationToken).ConfigureAwait(false))
                return (account, true);

            // Taken since: the row of the account that lost the contact, if one was found, is still held.
            if (found is not null)
                await store.LetGoAsync(cancellationToken).ConfigureAwait(false);
        }

        Moved(logger);
        throw new InvalidOperationException("The contact moved to another account at every lookup of the sign-in.");
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Sign-in with a code came to {Class}")]
    private static partial void Came(ILogger logger, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Sign-in with a code failed: the contact moved to another account at every lookup")]
    private static partial void Moved(ILogger logger);
}
