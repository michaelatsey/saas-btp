using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Recoveries;

/// <summary>What a recovery's stop and its cancellation write alike (TSK-7; BP002-R11, BP002-R15; #283).</summary>
internal static class RecoveryEnding
{
    /// <summary>
    /// Writes the end of <paramref name="recovery"/>, stopped or cancelled, counts it against the requesting contact
    /// (ADR-ARCH-056 decision 1), and records <paramref name="notice"/> to every contact the account holds, those it
    /// suspended included. The caller holds the contact's wait, has ended the recovery's notices
    /// (<see cref="INotices.EndRecoveryAsync(RecoveryId, CancellationToken)"/>), and holds the account's row <c>for update</c>.
    /// </summary>
    public static async Task WriteAsync(
        IRecoveryRepository recoveries, INotices notices, Recovery recovery, Account account, Message notice, CancellationToken cancellationToken)
    {
        var endedAt = recovery.EndedAt!.Value;
        await recoveries.EndAsync(recovery, cancellationToken).ConfigureAwait(false);
        await recoveries.CountStopAsync(recovery.RequesterContact, endedAt, cancellationToken).ConfigureAwait(false);
        await notices.RecordAsync(
            account.Id, [.. account.Contacts.Select(held => held.Contact)], notice, endedAt, null, cancellationToken).ConfigureAwait(false);
    }
}
