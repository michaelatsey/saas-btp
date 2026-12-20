using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Recoveries;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>
/// Stops a pending recovery from one of its notices, with the notice's stop code or, when the recovery removes the
/// stronger factor, one of that factor's codes (contract.md §3.3, <c>POST /stop</c>; BP002-R11; ADR-ARCH-049 decisions 3,
/// 4 and 6; #284).
/// </summary>
/// <remarks>
/// <para>
/// One unit of work, in the order of ADR-ARCH-057 decision 5: the requesting contact's wait (c), the recovery's notices
/// and this one's tries (d), the account's row <c>for update</c> (e). The recovery is then read again: whichever of an
/// effect, a stop and a cancel commits first wins, and the others are told (ADR-ARCH-049 decision 6). What the stop
/// writes is what every stop and cancel writes (<see cref="RecoveryEnding"/>, #283); only then are the notices marked
/// ended, since a wrong code commits its count and leaves them as they are.
/// </para>
/// <para>
/// A wrong code is counted on this notice alone, and commits nothing else: never on the contact's sign-in, whose lock does
/// not apply here, and never on the account's factor, whose locks neither apply nor grow (ADR-ARCH-047 decision 4,
/// ADR-ARCH-049 decision 4). A code not written as one can match none: it is answered as a wrong one and not counted.
/// </para>
/// </remarks>
internal sealed class StopFromNoticeHandler(
    StopNotices notices,
    IRecoveryStopStore store,
    INoticeStopStore stops,
    IRecoveryRepository recoveries,
    IAccountRepository accounts,
    IFactorStore factors,
    ICodeHasher hasher,
    INotices told,
    TimeProvider clock)
{
    /// <summary>Stops, with a stop code, the recovery of the notice <paramref name="secret"/> names.</summary>
    /// <param name="secret">The secret as received; null when missing.</param>
    /// <param name="code">The stop code as entered.</param>
    /// <param name="hostStopped">The host's stop, never the request's: a client that leaves does not escape a count.</param>
    public Task<StopPageAnswer> WithStopCodeAsync(string? secret, string code, CancellationToken hostStopped) =>
        StopAsync(
            secret,
            notice => SignInCode.TryParse(code, out _),
            (notice, stop, token) => TryStopCodeAsync(notice, stop, code, token),
            hostStopped);

    /// <summary>Stops, with a code of the stronger factor, the recovery of the notice <paramref name="secret"/> names.</summary>
    /// <param name="secret">The secret as received; null when missing.</param>
    /// <param name="code">The factor code as entered.</param>
    /// <param name="hostStopped">As <see cref="WithStopCodeAsync"/>'s.</param>
    public Task<StopPageAnswer> WithFactorCodeAsync(string? secret, string code, CancellationToken hostStopped) =>
        StopAsync(
            secret,
            notice => notice.RemovesFactor && FactorCode.IsWellFormed(code),
            (notice, stop, token) => TryFactorCodeAsync(notice, stop, code, token),
            hostStopped);

    private async Task<StopPageAnswer> StopAsync(
        string? secret,
        Func<StopNotice, bool> mayMatch,
        Func<StopNotice, NoticeStop, CancellationToken, Task<StopPageAnswer?>> refusal,
        CancellationToken hostStopped)
    {
        var notice = await notices.FindAsync(secret, hostStopped).ConfigureAwait(false);
        if (notice is not { Pending: true })
            return StopPageAnswer.Of(notice);
        if (!mayMatch(notice))
            return new StopPageAnswer.WrongCode();

        var answer = await store.InUnitOfWorkAsync(token => StopAsync(notice, refusal, token), hostStopped).ConfigureAwait(false);
        if (answer is StopPageAnswer.Stopped)
            await told.SendRecordedAsync(hostStopped).ConfigureAwait(false);
        return answer ?? await notices.ReadEndedAsync(secret, hostStopped).ConfigureAwait(false);
    }

    /// <summary>The stop's unit of work; null when the recovery has ended.</summary>
    private async Task<StopPageAnswer?> StopAsync(
        StopNotice notice, Func<StopNotice, NoticeStop, CancellationToken, Task<StopPageAnswer?>> refusal, CancellationToken cancellationToken)
    {
        await RecoveryEnding.HoldWaitAsync(recoveries, notice.RequesterContact, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        if (await stops.HoldAllAsync(notice, cancellationToken).ConfigureAwait(false) is not { } stop
            || !await accounts.HoldForChangeAsync(notice.Account, cancellationToken).ConfigureAwait(false)
            || await recoveries.FindPendingAsync(notice.Recovery, cancellationToken).ConfigureAwait(false) is not { } recovery)
        {
            return null;
        }

        if (await refusal(notice, stop, cancellationToken).ConfigureAwait(false) is { } refused)
            return refused;

        var account = await accounts.FindAsync(recovery.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account with a pending recovery has no contact.");
        await told.EndRecoveryAsync(recovery.Id, cancellationToken).ConfigureAwait(false);
        recovery.Stop(Actor.Anonymous, clock);
        await RecoveryEnding.WriteAsync(
            recoveries, told, recovery, account, Message.RecoveryStopped(recovery.RequestedAt), cancellationToken).ConfigureAwait(false);
        return new StopPageAnswer.Stopped();
    }

    /// <summary>Why the stop code stops nothing, its failure counted, or null when it is the right one.</summary>
    private async Task<StopPageAnswer?> TryStopCodeAsync(StopNotice notice, NoticeStop stop, string code, CancellationToken cancellationToken)
    {
        var (after, check) = stop.Verify(hash => hasher.Matches(hash, code), clock.GetUtcNow());
        if (!ReferenceEquals(after, stop))
            await stops.SaveAsync(notice, after, cancellationToken).ConfigureAwait(false);

        return check switch
        {
            StopCodeCheck.Correct => null,
            StopCodeCheck.Wrong => new StopPageAnswer.WrongCode(),
            StopCodeCheck.Expired => new StopPageAnswer.ExpiredCode(),
            _ => throw new InvalidOperationException($"A stop code came to a check the handler does not answer: {check}."),
        };
    }

    /// <summary>
    /// Why the factor code stops nothing, its failure counted on the notice, or null when it is one of the factor's unused
    /// codes, which this uses. During the path's wait nothing is verified.
    /// </summary>
    private async Task<StopPageAnswer?> TryFactorCodeAsync(StopNotice notice, NoticeStop stop, string code, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (stop.FactorRefusedUntil(now) is { } until)
            return new StopPageAnswer.FactorWaits(until);
        if (await factors.RemainingAsync(notice.Account, cancellationToken).ConfigureAwait(false) is > 0
            && await factors.RedeemAsync(notice.Account, code, now, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var after = stop.FactorFailed(now);
        await stops.SaveAsync(notice, after, cancellationToken).ConfigureAwait(false);
        return after.FactorRefusedUntil(now) is { } waits ? new StopPageAnswer.FactorWaits(waits) : new StopPageAnswer.WrongCode();
    }
}
