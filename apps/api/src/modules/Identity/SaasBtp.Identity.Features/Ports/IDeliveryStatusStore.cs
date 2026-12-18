namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// Records the delivery statuses the providers report (contract.md §2 "Delivery statuses", ADR-ARCH-045 decision 2):
/// recorded, never relied on. It has no read method, so that no handler can decide an answer of BP-002 on a status
/// (#265, Done when 2); the operator console's reading is its own sub-issue (#288).
/// </summary>
/// <remarks>
/// Its implementation records in a unit of work of its own, one insert that does nothing on conflict: a replay of a
/// report already recorded adds nothing (ADR-ARCH-075). It is registered with the module's persistence only.
/// </remarks>
internal interface IDeliveryStatusStore
{
    /// <summary>Records <paramref name="status"/>, unless the same report is recorded already.</summary>
    /// <param name="status">The status a verified callback reported.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    Task RecordAsync(DeliveryStatus status, CancellationToken cancellationToken);
}
