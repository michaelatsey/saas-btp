using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Recoveries;

/// <summary>What a recovery's stop and its cancellation write alike (TSK-7; BP002-R11, BP002-R15; #283).</summary>
internal static class RecoveryEnding
{
    /// <summary>
    /// Takes class (c) for the end of a recovery: the wait of the contact it was asked through. An assisted recovery was
    /// asked through none, and shares no budget with the self-service ones (ADR-ARCH-056 decision 1): nothing to hold.
    /// </summary>
    public static async Task HoldWaitAsync(
        IRecoveryRepository recoveries, string? requesterContact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (requesterContact is not null)
            await recoveries.HoldSelfServiceWaitAsync(requesterContact, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the end of <paramref name="recovery"/>, stopped or cancelled, counts it against the requesting contact,
    /// when there is one (ADR-ARCH-056 decision 1), and records <paramref name="notice"/> to every contact the account holds, those it
    /// suspended included. The caller holds the contact's wait (<see cref="HoldWaitAsync"/>), has ended the recovery's notices
    /// (<see cref="INotices.EndRecoveryAsync(RecoveryId, CancellationToken)"/>), and holds the account's row <c>for update</c>.
    /// </summary>
    public static async Task WriteAsync(
        IRecoveryRepository recoveries, INotices notices, Recovery recovery, Account account, Message notice, CancellationToken cancellationToken)
    {
        var endedAt = recovery.EndedAt!.Value;
        await recoveries.EndAsync(recovery, cancellationToken).ConfigureAwait(false);
        if (recovery.RequesterContact is { } requester)
            await recoveries.CountStopAsync(requester, endedAt, cancellationToken).ConfigureAwait(false);
        await notices.RecordAsync(
            account.Id, [.. account.Contacts.Select(held => held.Contact)], notice, endedAt, null, cancellationToken).ConfigureAwait(false);
    }
}
