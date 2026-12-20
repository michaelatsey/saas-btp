using SaasBtp.Identity.Adapters.Persistence.Recoveries;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that erases the recovery waits that can delay no request (ADR-ARCH-079 decision 5), through
/// <see cref="RecoveryWaitErasure"/>: one batch of each kind's in a unit of work of its own, again while a full batch comes back.
/// </summary>
internal sealed class RecoveryWaitErasureJob(RecoveryWaitErasure erasure) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var selfService = await erasure.EraseSelfServiceAsync(cancellationToken).ConfigureAwait(false);
        var assisted = await erasure.EraseAssistedAsync(cancellationToken).ConfigureAwait(false);
        return Math.Max(selfService, assisted) == RecoveryWaitErasure.BatchSize;
    }
}
