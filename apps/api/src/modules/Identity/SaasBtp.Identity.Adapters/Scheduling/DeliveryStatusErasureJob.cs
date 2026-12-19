using SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that erases the delivery statuses past their kept time that no kept notice is tied to
/// (ADR-ARCH-079 decision 3), through <see cref="DeliveryStatusErasure"/>, each batch in a unit of work of its own,
/// again while a full batch comes back.
/// </summary>
internal sealed class DeliveryStatusErasureJob(DeliveryStatusErasure erasure) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await erasure.EraseAsync(cancellationToken).ConfigureAwait(false) == DeliveryStatusErasure.BatchSize;
}
