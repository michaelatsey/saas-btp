using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;

/// <summary>
/// The delivery statuses in <c>identity.delivery_statuses</c> (<c>0016__identity__create_delivery_statuses.sql</c>,
/// ADR-ARCH-075): one insert that does nothing on conflict, so that a replay of a report recorded already adds
/// nothing, in a unit of work of its own, whose explicit transaction every command of the Identity context needs
/// (MicroKit's <see cref="ITransactionalUnitOfWork"/>, ADR-ARCH-053 decision 4). It reads nothing: the statuses are
/// recorded, never relied on (ADR-ARCH-045 decision 2).
/// </summary>
/// <remarks>
/// Lock order (ADR-ARCH-057 decision 5, as ADR-ARCH-075 extends it): the insert holds no other lock and awaits nothing
/// after it but the commit; it waits at most on a concurrent insert of the same key.
/// </remarks>
internal sealed class DeliveryStatusStore(ITransactionalUnitOfWork unitOfWork, IdentityStoreDbContext context, TimeProvider clock) : IDeliveryStatusStore
{
    /// <inheritdoc />
    public Task RecordAsync(DeliveryStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);

        // Npgsql writes to timestamptz only an instant of offset 0: each one is brought to UTC first.
        var receivedAt = clock.GetUtcNow().ToUniversalTime();
        var row = (Context: context, Id: Guid.CreateVersion7(receivedAt), Channel: CodeRouteConverter.ToToken(status.Channel), Status: status,
            ReportedAt: status.ReportedAt?.ToUniversalTime(), ReceivedAt: receivedAt);
        return unitOfWork.ExecuteAsync(
            static (row, token) => row.Context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.delivery_statuses (id, channel, provider_message_id, status, error_code, event_id, reported_at, received_at)
                values ({row.Id}, {row.Channel}, {row.Status.ProviderMessageId}, {row.Status.Status}, {row.Status.ErrorCode}, {row.Status.EventId}, {row.ReportedAt}, {row.ReceivedAt})
                on conflict do nothing
                """,
                token),
            row,
            cancellationToken);
    }
}
