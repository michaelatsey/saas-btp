using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.DeliveryStatuses.Record;

/// <summary>What the endpoint answers a callback.</summary>
internal enum CallbackAnswer
{
    /// <summary>200 with no body: recorded, a replay of a recorded report, or an event that is no status.</summary>
    Accepted,

    /// <summary>400 with no body: signed, but no status of the provider's form. Nothing recorded.</summary>
    Malformed,

    /// <summary>403 with no body: not authenticated as the provider documents. Nothing recorded.</summary>
    Refused,
}

/// <summary>
/// Records the delivery status a provider's callback reports (#265; contract.md §3.5; ADR-ARCH-045 decision 2;
/// ADR-ARCH-075): the callback is verified and read by <see cref="IDeliveryCallbacks"/>, and a reported status is
/// recorded by <see cref="IDeliveryStatusStore"/>. Nothing else is called, and no status is ever read.
/// </summary>
/// <remarks>
/// A failure of the store is not caught here: the endpoint answers it 500, so that a provider that retries sends
/// the report again.
/// </remarks>
internal sealed class RecordDeliveryStatusHandler(IDeliveryCallbacks callbacks, IDeliveryStatusStore store)
{
    /// <summary>Verifies, reads and records <paramref name="callback"/>.</summary>
    /// <param name="callback">The callback as received.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>What to answer.</returns>
    public async Task<CallbackAnswer> HandleAsync(DeliveryCallback callback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callback);

        switch (callbacks.Read(callback))
        {
            case CallbackVerdict.Reported reported:
                await store.RecordAsync(reported.Status, cancellationToken).ConfigureAwait(false);
                return CallbackAnswer.Accepted;
            case CallbackVerdict.Ignored:
                return CallbackAnswer.Accepted;
            case CallbackVerdict.Malformed:
                return CallbackAnswer.Malformed;
            default:
                return CallbackAnswer.Refused;
        }
    }
}
