using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Recoveries;

namespace SaasBtp.Identity.Features.SignIn.StopRecovery;

/// <summary>
/// Stops the pending recovery that suspends a contact, with the code sent to it to sign in (TSK-7; contract.md §3.1, §5;
/// BP002-R10, BP002-R11; ADR-ARCH-049 decision 6; #283). Nobody is signed in by it.
/// </summary>
/// <remarks>
/// <para>
/// One unit of work, in the order ADR-ARCH-057 decision 5 gives the stop taken at sign-in: the contact's challenge (b), the
/// code verified on it as at sign-in; only after a correct code, the account looked up and its recovery read without a
/// lock; then the requesting contact's wait (c), the recovery's notices (d), the account's row <c>for update</c> (e), and
/// the recovery read again. A wrong, expired or locked answer comes from the challenge alone, so it is the same for every
/// contact (BP002-R10, contract.md §4).
/// </para>
/// <para>
/// It stops only the recovery read before the locks, whose wait and notices it holds. When that one has ended meanwhile,
/// by its effect, another stop or a cancel, whichever committed first won (ADR-ARCH-049 decision 6): it is answered as
/// ended, even if another was asked since, which the same code, not used, can then stop.
/// </para>
/// <para>
/// "Has already taken effect" is said of the recovery read before the locks, and of one that removed the contact after the
/// code presented was sent: the sign-in pages answered that code while the recovery was pending. A code sent after the
/// effect is one of a contact nothing suspends.
/// </para>
/// <para>Every outcome is logged once by its class, never the contact, the code or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class StopRecoveryHandler(
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IAccountRepository accounts,
    IRecoveryRepository recoveries,
    IRecoveryStopStore store,
    INotices notices,
    TimeProvider clock,
    ILogger<StopRecoveryHandler> logger)
{
    /// <summary>Stops the recovery that suspends <paramref name="contact"/>, proved by <paramref name="code"/>.</summary>
    /// <param name="contact">The contact as written.</param>
    /// <param name="code">The code as written.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    public async Task<StopRecoveryOutcome> StopAsync(
        string? contact, string? code, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var outcome = await ReadAndStopAsync(contact, code, requestAborted).ConfigureAwait(false);
        Came(logger, outcome.GetType().Name);
        if (outcome is StopRecoveryOutcome.Stopped)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    private async Task<StopRecoveryOutcome> ReadAndStopAsync(string? text, string? code, CancellationToken cancellationToken)
    {
        var reading = contacts.Read(text);
        var malformed = !SignInCode.TryParse(code, out _);
        if (reading.IsFailure || malformed)
            return new StopRecoveryOutcome.Unusable(reading.IsFailure, malformed);

        // Above the limit on code tries per client address, nothing is held, verified or counted (ADR-ARCH-076 decision 3).
        if (verifier.Admit() is { } refusedUntil)
            return new StopRecoveryOutcome.Locked(refusedUntil);

        return await store.InUnitOfWorkAsync(token => VerifyAndStopAsync(reading.Value, code, token), cancellationToken).ConfigureAwait(false);
    }

    private async Task<StopRecoveryOutcome> VerifyAndStopAsync(Contact contact, string? code, CancellationToken cancellationToken)
    {
        var challenge = await challenges.HoldAsync(contact, cancellationToken).ConfigureAwait(false);
        var verified = verifier.Handle(challenge, code);
        verifier.End();
        switch (verified)
        {
            case VerifyCodeOutcome.Wrong:
                return new StopRecoveryOutcome.Wrong();

            case VerifyCodeOutcome.Expired:
                return new StopRecoveryOutcome.Expired();

            case VerifyCodeOutcome.Locked locked:
                return new StopRecoveryOutcome.Locked(locked.RetryAt);

            case VerifyCodeOutcome.Correct correct:
                var recovery = await SuspendingAsync(contact, cancellationToken).ConfigureAwait(false);
                if (recovery is not null && await EndAsync(recovery, cancellationToken).ConfigureAwait(false))
                {
                    // At the instant it was verified: waiting for the account's row does not expire it.
                    challenge.Use(correct.VerifiedAt);
                    return new StopRecoveryOutcome.Stopped();
                }

                return await TookEffectAsync(recovery, contact, challenge.Live!.SentAt, cancellationToken).ConfigureAwait(false)
                    ? new StopRecoveryOutcome.AlreadyTookEffect()
                    : new StopRecoveryOutcome.NothingToStop();

            default:
                throw new InvalidOperationException("A code came to an outcome the stop does not answer.");
        }
    }

    /// <summary>The pending recovery that removes <paramref name="contact"/> from the account that holds it, or null; read with no lock.</summary>
    private async Task<Recovery?> SuspendingAsync(Contact contact, CancellationToken cancellationToken)
    {
        var holder = await accounts.FindByContactAsync(contact, cancellationToken).ConfigureAwait(false);
        if (holder is null)
            return null;

        var pending = await recoveries.PendingAsync(holder.Id, cancellationToken).ConfigureAwait(false);
        return pending is not null && pending.RemovedContacts.Contains(contact)
            ? await recoveries.FindPendingAsync(pending.Id, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Takes the locks (c) to (e), and ends <paramref name="read"/> when it is still pending under them.</summary>
    /// <returns>Whether it was: false when it ended meanwhile, nothing written.</returns>
    private async Task<bool> EndAsync(Recovery read, CancellationToken cancellationToken)
    {
        await RecoveryEnding.HoldWaitAsync(recoveries, read.RequesterContact, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await notices.EndRecoveryAsync(read.Id, cancellationToken).ConfigureAwait(false);
        await accounts.HoldForChangeAsync(read.Account, cancellationToken).ConfigureAwait(false);

        // The second reading, of the same recovery only.
        if (await recoveries.FindPendingAsync(read.Id, cancellationToken).ConfigureAwait(false) is not { } recovery)
            return false;

        var account = await accounts.FindAsync(recovery.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account with a pending recovery has no contact.");
        recovery.Stop(Actor.Anonymous, clock);
        await RecoveryEnding.WriteAsync(
            recoveries, notices, recovery, account, Message.RecoveryStopped(recovery.RequestedAt), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Whether the recovery the person was told of took effect before this stop.</summary>
    private async Task<bool> TookEffectAsync(Recovery? read, Contact contact, DateTimeOffset codeSentAt, CancellationToken cancellationToken)
    {
        if (read is not null
            && await recoveries.LastEndedAsync(read.Account, cancellationToken).ConfigureAwait(false) is { Outcome: RecoveryOutcome.TookEffect } last
            && last.Id == read.Id)
        {
            return true;
        }

        return await recoveries.TookEffectSinceAsync(contact, codeSentAt, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Stopping a recovery at sign-in came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}
