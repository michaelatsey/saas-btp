using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Recoveries.TakeEffect;

/// <summary>
/// Takes the effect of a recovery, self-service (TSK-6; #282) or assisted (TSK-9; #287), once its delay has passed
/// (BP002-R13 to BP002-R15; contract.md §5), for the scheduler: at most once, in one unit of work.
/// </summary>
/// <remarks>
/// <para>
/// The account that holds the new contact is looked up first, in a unit of work of its own, so that its lock (a) comes
/// before every other. Then, in the order of ADR-ARCH-057 decision 5: that account's advisory lock (a) and, at once,
/// whether it has a profile (ADR-ARCH-054 decision 3), an answer no other unit of work can change until this one ends;
/// the requesting contact's wait (c); the notices of this recovery, and of the other account's own when that account is to
/// end, in one statement (d); both accounts' rows <c>for update</c>, in ascending identifier (e); the tokens (f) and the
/// authorizations (g) of the sessions that end, one statement each.
/// </para>
/// <para>
/// Everything is decided on the second reading, under those rows. When what was read before them has changed (the recovery
/// has ended, another account holds the new contact, or the other account's own recovery is another), everything is rolled
/// back and it starts again from a new lookup, at most <see cref="Attempts"/> times; then the next run takes it.
/// </para>
/// <para>
/// With a profile, the recovery does not take effect (BP002-R14, BP002-AC-50): nothing of either account changes, the
/// other account's recovery and notices included, nor the requesting contact's wait, which only a request that takes effect
/// returns to none (ADR-ARCH-056 decision 1). Otherwise the other account, if any, ends with everything it holds, its
/// contacts told, and the recovered account loses and gains what the recovery names. With its factor go the proofs of it,
/// of every session (ADR-ARCH-048 decisions 1 and 6). The notices go to every contact held before, the removed ones
/// included and the new one not (BP002-R15), and are sent once committed.
/// </para>
/// <para>
/// An assisted recovery is taken alike: it was asked through no contact, so no wait is held or reset (ADR-ARCH-056
/// decision 1), and it removes every contact the account held, and its factor if it had one. Its record gets the row of
/// its outcome with its end (ADR-ARCH-050 decision 3), from <see cref="IRecoveryRepository.EndAsync"/>; the other
/// account's pending one, ended with that account, from <see cref="IRecoveryRepository.DeleteOfAsync"/>.
/// </para>
/// </remarks>
internal sealed partial class TakeRecoveryEffectHandler(
    IRecoveryEffectStore effects,
    IRecoveryRepository recoveries,
    IAccountRepository accounts,
    IAccountProfileQueries profiles,
    IFactorStore factors,
    INotices notices,
    TimeProvider clock,
    ILogger<TakeRecoveryEffectHandler> logger)
{
    /// <summary>How many times one run starts an effect again when what it read changed before its locks.</summary>
    internal const int Attempts = 3;

    /// <summary>The recoveries due now, the first due first.</summary>
    /// <param name="cancellationToken">The host's stop.</param>
    public async Task<IReadOnlyList<RecoveryId>> DueAsync(CancellationToken cancellationToken) =>
        (await effects.InUnitOfWorkAsync<IReadOnlyList<RecoveryId>>(
            async token => await recoveries.DueAsync(clock.GetUtcNow(), token).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false))!;

    /// <summary>Takes the effect of <paramref name="recovery"/>, and sends its notices once it has committed.</summary>
    /// <param name="recovery">A recovery <see cref="DueAsync"/> returned.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    public async Task<TakeRecoveryEffectOutcome> TakeAsync(RecoveryId recovery, CancellationToken cancellationToken)
    {
        var outcome = TakeRecoveryEffectOutcome.Deferred;
        for (var attempt = 0; attempt < Attempts && outcome is TakeRecoveryEffectOutcome.Deferred; attempt++)
            outcome = await AttemptAsync(recovery, cancellationToken).ConfigureAwait(false);

        Came(logger, recovery.Value, outcome);
        if (outcome is TakeRecoveryEffectOutcome.TookEffect or TakeRecoveryEffectOutcome.DidNotTakeEffect)
            await notices.SendRecordedAsync(cancellationToken).ConfigureAwait(false);

        return outcome;
    }

    private async Task<TakeRecoveryEffectOutcome> AttemptAsync(RecoveryId id, CancellationToken cancellationToken)
    {
        var read = await effects.InUnitOfWorkAsync(
            async token => await recoveries.FindPendingAsync(id, token).ConfigureAwait(false) is { } pending
                ? new Read(pending, await HolderAsync(pending, token).ConfigureAwait(false))
                : null,
            cancellationToken).ConfigureAwait(false);
        if (read is null)
            return TakeRecoveryEffectOutcome.AlreadyEnded;

        var taken = await effects.InUnitOfWorkAsync(token => TakeAsync(read, token), cancellationToken).ConfigureAwait(false);
        return taken?.Outcome switch
        {
            null => TakeRecoveryEffectOutcome.Deferred,
            RecoveryOutcome.TookEffect => TakeRecoveryEffectOutcome.TookEffect,
            _ => TakeRecoveryEffectOutcome.DidNotTakeEffect,
        };
    }

    /// <summary>The effect's unit of work: the recovery, ended, or null when what was read has changed.</summary>
    private async Task<Recovery?> TakeAsync(Read read, CancellationToken cancellationToken)
    {
        var (id, account, holder) = (read.Recovery.Id, read.Recovery.Account, read.Holder);

        // (a), then at once the question it protects.
        var hasProfile = false;
        if (holder is { } locked)
        {
            await effects.HoldAsync(locked, cancellationToken).ConfigureAwait(false);
            hasProfile = await profiles.ExistsAsync(locked, cancellationToken).ConfigureAwait(false);
        }

        // Only an account without a profile ends: of one that has a profile, no row is touched.
        var ending = hasProfile ? null : holder;
        var othersRecovery = await PendingOfAsync(ending, cancellationToken).ConfigureAwait(false);

        await RecoveryEnding.HoldWaitAsync(recoveries, read.Recovery.RequesterContact, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await notices.EndRecoveryAsync(othersRecovery is { } others ? [id, others] : [id], cancellationToken).ConfigureAwait(false);
        await AccountLocks.HoldBothForChangeAsync(accounts, account, holder, cancellationToken).ConfigureAwait(false);

        // The second reading.
        var recovery = await recoveries.FindPendingAsync(id, cancellationToken).ConfigureAwait(false);
        if (recovery is null
            || await HolderAsync(recovery, cancellationToken).ConfigureAwait(false) != holder
            || await PendingOfAsync(ending, cancellationToken).ConfigureAwait(false) != othersRecovery)
        {
            return null;
        }

        var recovered = await accounts.FindAsync(account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account with a pending recovery has no contact.");
        Contact[] heldBefore = [.. recovered.Contacts.Select(held => held.Contact)];
        if (hasProfile)
        {
            recovery.DoNotTakeEffect(Actor.System, clock);
            await notices.RecordAsync(
                account, heldBefore, Message.RecoveryDidNotTakeEffect(recovery.RequestedAt), recovery.EndedAt!.Value, null, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            recovery.TakeEffect(Actor.System, clock);
            recovered.Recover(recovery);
            await ChangeAsync(recovery, recovered, heldBefore, ending, cancellationToken).ConfigureAwait(false);
        }

        await recoveries.EndAsync(recovery, cancellationToken).ConfigureAwait(false);
        return recovery;
    }

    private async Task ChangeAsync(
        Recovery recovery, Account recovered, Contact[] heldBefore, AccountId? ending, CancellationToken cancellationToken)
    {
        // The other account first: its contact is free before the recovered account's commit writes it.
        if (ending is { } other)
            await EndAccountAsync(other, recovery.AddedContact!, recovery.EndedAt!.Value, cancellationToken).ConfigureAwait(false);

        await accounts.UpdateAsync(recovered, cancellationToken).ConfigureAwait(false);
        if (recovery.RemovesFactor)
        {
            await factors.RemoveAsync(recovered.Id, recovery.EndedAt!.Value, Actor.System, cancellationToken).ConfigureAwait(false);
            await factors.VoidProofsAsync(recovered.Id, cancellationToken).ConfigureAwait(false);
        }

        if (recovery.RequesterContact is { } requester)
            await recoveries.ResetSelfServiceWaitAsync(requester, cancellationToken).ConfigureAwait(false);
        await notices.RecordAsync(
            recovered.Id,
            heldBefore,
            Message.RecoveryTookEffect(
                recovery.RequestedAt, Removals.Of(recovery.RemovedContacts, recovery.RemovesFactor), recovery.AddedContact),
            recovery.EndedAt!.Value,
            null,
            cancellationToken).ConfigureAwait(false);
        await effects.EndSessionsAsync(recovered.Id, recovery.RemovedContacts, ending, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends the account, without a profile, that held <paramref name="passed"/> (BP002-R14): every contact it held is told
    /// which one joined another account (contract.md §7, "Account ended").
    /// </summary>
    private async Task EndAccountAsync(AccountId other, Contact passed, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var ended = await accounts.FindAsync(other, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The account that holds the new contact has no contact.");
        await recoveries.DeleteOfAsync(other, at, cancellationToken).ConfigureAwait(false);
        await accounts.EndAsync(other, cancellationToken).ConfigureAwait(false);
        await notices.RecordAsync(
            other, [.. ended.Contacts.Select(held => held.Contact)], Message.AccountEnded(passed, at), at, null, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The account that holds the recovery's new contact, or null when none does or it adds none.</summary>
    private async Task<AccountId?> HolderAsync(Recovery recovery, CancellationToken cancellationToken) =>
        recovery.AddedContact is { } added
            ? (await accounts.FindByContactAsync(added, cancellationToken).ConfigureAwait(false))?.Id
            : null;

    private async Task<RecoveryId?> PendingOfAsync(AccountId? account, CancellationToken cancellationToken) =>
        account is { } other ? (await recoveries.PendingAsync(other, cancellationToken).ConfigureAwait(false))?.Id : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Taking the effect of the recovery {RecoveryId} came to {Outcome}")]
    private static partial void Came(ILogger logger, Guid recoveryId, TakeRecoveryEffectOutcome outcome);

    /// <summary>What is read before any lock: the recovery, and the account that holds its new contact.</summary>
    private sealed record Read(Recovery Recovery, AccountId? Holder);
}
