using SaasBtp.Identity.Adapters.Persistence.Recoveries;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that erases the recovery waits that can delay no request (ADR-ARCH-079 decision 5), through
/// <see cref="RecoveryWaitErasure"/>, each batch in a unit of work of its own, again while a full batch comes back.
/// </summary>
internal sealed class RecoveryWaitErasureJob(RecoveryWaitErasure erasure) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await erasure.EraseAsync(cancellationToken).ConfigureAwait(false) == RecoveryWaitErasure.BatchSize;
}
