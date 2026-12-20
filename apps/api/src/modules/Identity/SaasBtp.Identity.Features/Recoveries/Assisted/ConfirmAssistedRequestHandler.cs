using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Recoveries.Assisted;

/// <summary>
/// An assisted recovery's requester proves the new contact on their own device (TSK-9; contract.md §3.4, §4, §5; BP002-R9,
/// BP002-R10, BP002-R14; ADR-ARCH-056 decision 1; #286). Nobody is signed in by it.
/// </summary>
/// <remarks>
/// <para>
/// One unit of work, in the order of ADR-ARCH-057 decision 5: the new contact's challenge (b), the code verified on it as at
/// sign-in; then the request that code was sent for, and whether the new contact's account has a profile, read with no
/// lock; the new contact's wait (c); the row <c>for update</c> of the account that holds the former contact (e); its
/// sessions, (f) then (g). The recovery, its record and its notices are inserted under that row.
/// </para>
/// <para>
/// After a correct code of an assisted request there are two answers. The new contact's account has a profile: refused,
/// whatever the former contact, which is not looked up yet, and nothing is written, the code included. Otherwise the request
/// is recorded, the code used and the request counted, whether an account holds the former contact or none, has a recovery
/// pending, holds the new contact already, or the new contact has had its request in 30 days: the answer tells none of
/// these from another, and only the log's class of them all is written (contract.md §6). The whole responses are the same
/// (contract.md §4); their duration is not made so: beginning a recovery runs more statements before the answer, and
/// waits for the account's row. Only the notices' sending, by far the longest part, is left until after it.
/// </para>
/// <para>
/// A correct code that no assisted request sent, a sign-in's, is answered as an expired one and stays as it is: it would
/// otherwise serve for a former contact nobody named. Only whoever reads that contact's messages can see it.
/// </para>
/// <para>
/// A former contact that moves to another account while its holder's row is awaited is looked up again, the first row let go
/// first, at most <see cref="Attempts"/> times, as at sign-in; past them the unit of work is rolled back, the code unused.
/// </para>
/// </remarks>
internal sealed partial class ConfirmAssistedRequestHandler(
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IAssistedRequestStore requests,
    IAccountProfileQueries profiles,
    IAccountRepository accounts,
    IRecoveryRepository recoveries,
    IFactorStore factors,
    ISessionStore sessions,
    INotices notices,
    TimeProvider clock,
    ILogger<ConfirmAssistedRequestHandler> logger)
{
    /// <summary>How many times the holder of the former contact is looked up.</summary>
    internal const int Attempts = 3;

    /// <summary>Confirms the assisted request whose code was sent to <paramref name="contact"/>.</summary>
    /// <param name="contact">The new contact as written.</param>
    /// <param name="code">The code as written.</param>
    /// <param name="hostStopped">The host's stop, never the request's: a client that leaves does not escape a count.</param>
    /// <returns>The answer; <see cref="SendNoticesAsync"/> is called once it has been given.</returns>
    public async Task<ConfirmAssistedRequestOutcome> ConfirmAsync(string? contact, string? code, CancellationToken hostStopped)
    {
        var outcome = await ReadAndConfirmAsync(contact, code, hostStopped).ConfigureAwait(false);
        Came(logger, outcome.GetType().Name);
        return outcome;
    }

    /// <summary>
    /// Sends the notices a recovery recorded. The caller answers first: sending them takes time only when an account holds
    /// the former contact. One not sent is the scheduler's.
    /// </summary>
    /// <param name="hostStopped">The host's stop.</param>
    public Task SendNoticesAsync(CancellationToken hostStopped) => notices.SendRecordedAsync(hostStopped);

    private async Task<ConfirmAssistedRequestOutcome> ReadAndConfirmAsync(string? text, string? code, CancellationToken cancellationToken)
    {
        // A contact no code was sent to, or an entry written as no code is: it can match none, and is not counted.
        var reading = contacts.Read(text);
        if (reading.IsFailure || !SignInCode.TryParse(code, out _))
            return new ConfirmAssistedRequestOutcome.Wrong();

        // Above the limit on code tries per client address, nothing is held, verified or counted (ADR-ARCH-076 decision 3).
        if (verifier.Admit() is { } refusedUntil)
            return new ConfirmAssistedRequestOutcome.Locked(refusedUntil);

        return await requests.InUnitOfWorkAsync(token => VerifyAndRecordAsync(reading.Value, code, token), cancellationToken).ConfigureAwait(false);
    }

    private async Task<ConfirmAssistedRequestOutcome> VerifyAndRecordAsync(Contact added, string? code, CancellationToken cancellationToken)
    {
        var challenge = await challenges.HoldAsync(added, cancellationToken).ConfigureAwait(false);
        var verified = verifier.Handle(challenge, code);
        verifier.End();
        switch (verified)
        {
            case VerifyCodeOutcome.Wrong:
                return new ConfirmAssistedRequestOutcome.Wrong();

            case VerifyCodeOutcome.Expired:
                return new ConfirmAssistedRequestOutcome.Expired();

            case VerifyCodeOutcome.Locked locked:
                return new ConfirmAssistedRequestOutcome.Locked(locked.RetryAt);

            case VerifyCodeOutcome.Correct correct:
                if (await requests.FindAsync(added, challenge.Live!.SentAt, cancellationToken).ConfigureAwait(false) is not { } request)
                    return new ConfirmAssistedRequestOutcome.Expired();
                if (await accounts.FindByContactAsync(added, cancellationToken).ConfigureAwait(false) is { } holder
                    && await profiles.ExistsAsync(holder.Id, cancellationToken).ConfigureAwait(false))
                {
                    return new ConfirmAssistedRequestOutcome.NewContactRefused();
                }

                // At the instant it was verified: waiting for a row does not expire it.
                challenge.Use(correct.VerifiedAt);
                if (await requests.TryCountAsync(added, correct.VerifiedAt, cancellationToken).ConfigureAwait(false))
                    await BeginOnHolderAsync(request, cancellationToken).ConfigureAwait(false);
                return new ConfirmAssistedRequestOutcome.Recorded();

            default:
                throw new InvalidOperationException("A code came to an outcome the assisted request does not answer.");
        }
    }

    /// <summary>Holds the account that holds the former contact, if any, and begins its recovery.</summary>
    private async Task BeginOnHolderAsync(AssistedRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if (await accounts.FindByContactAsync(request.Former, cancellationToken).ConfigureAwait(false) is not { } found)
                return;

            // The second reading, under the row.
            if (await requests.HoldAccountAsync(found.Id, cancellationToken).ConfigureAwait(false)
                && await accounts.FindByContactAsync(request.Former, cancellationToken).ConfigureAwait(false) is { } account
                && account.Id == found.Id)
            {
                await BeginAsync(account, request, cancellationToken).ConfigureAwait(false);
                return;
            }

            await requests.LetGoAsync(cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("The former contact moved to another account at every lookup of the assisted request.");
    }

    /// <summary>
    /// Begins the recovery of <paramref name="account"/>, unless one is pending (BP002-R12), whoever asked it, or the account
    /// holds the new contact, which signs in to it already.
    /// </summary>
    private async Task BeginAsync(Account account, AssistedRequest request, CancellationToken cancellationToken)
    {
        Contact[] held = [.. account.Contacts.Select(contact => contact.Contact)];
        if (held.Contains(request.Added) || await recoveries.PendingAsync(account.Id, cancellationToken).ConfigureAwait(false) is not null)
            return;

        var hasFactor = await factors.RemainingAsync(account.Id, cancellationToken).ConfigureAwait(false) is not null;
        var recovery = Recovery.RequestAssisted(account, hasFactor, request.Added, Actor.Anonymous, clock);
        await recoveries.AddAsync(recovery, cancellationToken).ConfigureAwait(false);
        await requests.AddRecordAsync(recovery, request, cancellationToken).ConfigureAwait(false);
        await sessions.EndAllAsync(account.Id, cancellationToken).ConfigureAwait(false);
        await notices.RecordAsync(
            account.Id, held, NoticeContent.AssistedRecoveryRequested(recovery.RequestedAt, recovery.DueAt), recovery.RequestedAt, recovery.Id,
            cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Confirming an assisted request came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}

/// <summary>What a code entered on the requester's page comes to.</summary>
internal abstract record ConfirmAssistedRequestOutcome
{
    private ConfirmAssistedRequestOutcome()
    {
    }

    /// <summary>The code was correct: the one answer, whether or not a recovery began (BP002-AC-56).</summary>
    internal sealed record Recorded : ConfirmAssistedRequestOutcome;

    /// <summary>The code was correct and the new contact's account has a profile (BP002-AC-59): nothing written.</summary>
    internal sealed record NewContactRefused : ConfirmAssistedRequestOutcome;

    /// <summary>The code is wrong, or the contact or the code cannot be read.</summary>
    internal sealed record Wrong : ConfirmAssistedRequestOutcome;

    /// <summary>The code has expired, was replaced or used, or no assisted request sent it.</summary>
    internal sealed record Expired : ConfirmAssistedRequestOutcome;

    /// <summary>Too many wrong codes.</summary>
    /// <param name="RetryAt">When a code is verified again.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : ConfirmAssistedRequestOutcome;
}
