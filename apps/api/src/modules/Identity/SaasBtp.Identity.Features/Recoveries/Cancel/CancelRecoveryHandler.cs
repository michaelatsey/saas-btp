using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Recoveries.Cancel;

/// <summary>
/// Cancels the pending recovery of the caller's account, signed in with a contact it keeps (TSK-7; contract.md §3.2, §5;
/// BP002-R11; ADR-ARCH-049 decisions 2 and 6; #283).
/// </summary>
/// <remarks>
/// <para>
/// One unit of work, in the order of ADR-ARCH-057 decision 5: the recovery read without a lock; its requesting contact's
/// wait (c); its notices (d); the account's row <c>for update</c> (e), under which the recovery is read again; the caller's
/// session, last. It cancels only the recovery read before the locks, whose wait and notices it holds: one asked since is
/// as one asked after this cancel.
/// </para>
/// <para>
/// A refusal writes nothing (contract.md §3.2): the recovery's notices, ended at (d) before the refusal is known, go on
/// being sent, since the unit of work is rolled back (<see cref="WritesNothing"/>).
/// </para>
/// <para>
/// "Has already taken effect" is said of the recovery read before the locks, and to the requester, the sessions signed in
/// with the contact it was asked through (ADR-ARCH-056 decision 1 counts requests by it), of the account's last one, for as long as it is stored (90 days,
/// ADR-ARCH-079): contract.md §3.2 gives no shorter time.
/// </para>
/// <para>Every outcome is logged once by its class, never a contact or an account (contract.md §6).</para>
/// </remarks>
internal sealed partial class CancelRecoveryHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    IRecoveryRepository recoveries,
    INotices notices,
    TimeProvider clock,
    ILogger<CancelRecoveryHandler> logger)
    : SignedInHandler<CancelRecoveryOutcome>(caller, accounts, sessions, recoveries)
{
    private RecoveryId? _read;

    /// <summary>Cancels the pending recovery, and sends its notices once it has committed.</summary>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, or null when the caller's session has ended: nothing written.</returns>
    public async Task<CancelRecoveryOutcome?> CancelAsync(CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is CancelRecoveryOutcome.Cancelled)
            await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);

        return outcome;
    }

    /// <inheritdoc />
    protected override bool WritesNothing(CancelRecoveryOutcome outcome) => outcome is not CancelRecoveryOutcome.Cancelled;

    /// <inheritdoc />
    protected override async Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        _read = (await Recoveries.PendingAsync(person.Account, cancellationToken).ConfigureAwait(false))?.Id;
        if (_read is not { } id || await Recoveries.FindPendingAsync(id, cancellationToken).ConfigureAwait(false) is not { } recovery)
            return;

        await RecoveryEnding.HoldWaitAsync(Recoveries, recovery.RequesterContact, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await notices.EndRecoveryAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<CancelRecoveryOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        var signedInWith = await Sessions.SignedInContactAsync(person, cancellationToken).ConfigureAwait(false);

        // The second reading, of the same recovery only.
        if (_read is not { } id || await Recoveries.FindPendingAsync(id, cancellationToken).ConfigureAwait(false) is not { } recovery)
            return await EndedAsync(person.Account, signedInWith, cancellationToken).ConfigureAwait(false);

        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");
        if (!recovery.Keeps(account, signedInWith))
            return new CancelRecoveryOutcome.ContactNotKept();

        recovery.Cancel(account, signedInWith, new Actor(person.Account.Value.ToString("D")), clock);
        await RecoveryEnding.WriteAsync(
            Recoveries, notices, recovery, account, Message.RecoveryCancelled(recovery.RequestedAt), cancellationToken).ConfigureAwait(false);
        return new CancelRecoveryOutcome.Cancelled();
    }

    private async Task<CancelRecoveryOutcome> EndedAsync(AccountId account, string? signedInWith, CancellationToken cancellationToken)
    {
        var last = await Recoveries.LastEndedAsync(account, cancellationToken).ConfigureAwait(false);
        return last is { Outcome: RecoveryOutcome.TookEffect }
            && (last.Id == _read || string.Equals(last.RequesterContact, signedInWith, StringComparison.Ordinal))
                ? new CancelRecoveryOutcome.AlreadyTookEffect()
                : new CancelRecoveryOutcome.NothingToCancel();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Cancelling a recovery came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}
