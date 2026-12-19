using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;

namespace SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;

/// <summary>
/// Erases the delivery statuses past their kept time (ADR-ARCH-079 decision 3): a notice's with it, and any other, a
/// code's included, 90 days after its receipt. A status is tied to a notice by its channel and its provider's message
/// identifier, together (ADR-ARCH-075). It returns counts of rows only: no status is read to decide anything
/// (ADR-ARCH-045 decision 2).
/// </summary>
/// <remarks>
/// Lock order: the statuses of a notice are deleted under that notice's lock, and the others with no other lock held.
/// Nothing else locks a status.
/// </remarks>
internal sealed class DeliveryStatusErasure(IdentityStoreDbContext context, TimeProvider clock)
{
    /// <summary>How many statuses one call of <see cref="EraseAsync"/> erases at most.</summary>
    internal const int BatchSize = 1000;

    /// <summary>How long after its receipt a status tied to no kept notice is kept.</summary>
    internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(90);

    /// <summary>Erases the statuses of the messages sent for <paramref name="notices"/>, whose rows the caller locked.</summary>
    /// <returns>How many statuses it erased.</returns>
    public Task<int> EraseOfNoticesAsync(Guid[] notices, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.delivery_statuses as status
            using identity.notice_sends as sent
            where sent.notice_id = any({notices})
              and sent.channel = status.channel and sent.provider_message_id = status.provider_message_id
            """,
            cancellationToken);

    /// <summary>
    /// Erases one batch of the statuses received <see cref="KeptFor"/> ago or more that are tied to no kept notice.
    /// </summary>
    /// <returns>How many statuses it erased.</returns>
    public Task<int> EraseAsync(CancellationToken cancellationToken)
    {
        var receivedBy = DailyCeilingStore.Now(clock) - KeptFor;
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.delivery_statuses
            where id in (
              select status.id from identity.delivery_statuses as status
              where status.received_at <= {receivedBy}
                and not exists (
                  select 1 from identity.notice_sends as sent
                  where sent.channel = status.channel and sent.provider_message_id = status.provider_message_id)
              order by status.id
              limit {BatchSize}
              for update skip locked)
            """,
            cancellationToken);
    }
}
