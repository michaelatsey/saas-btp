using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// Erases the waits between two recovery requests that can delay no request (ADR-ARCH-079 decision 5), those of the
/// self-service requests and those of the assisted ones (#286), each in its table.
/// </summary>
/// <remarks>
/// Lock order: class (c) of ADR-ARCH-057 decision 5, the only class it takes. It skips a wait another unit of work
/// holds; a request that waits on a wait being erased finds none, and creates it
/// (<see cref="RecoveryRepository.HoldSelfServiceWaitAsync"/>, <see cref="AssistedRequestStore.TryCountAsync"/>).
/// </remarks>
internal sealed class RecoveryWaitErasure(IdentityStoreDbContext context, TimeProvider clock)
{
    /// <summary>How many waits one call erases at most.</summary>
    internal const int BatchSize = 1000;

    /// <summary>
    /// Erases one batch of the waits that count no stop, or whose last stop is <see cref="RecoveryWait.Reset"/>
    /// old or more, after which the wait is none again (ADR-ARCH-056 decision 1), in ascending byte-wise order of the
    /// normalized value.
    /// </summary>
    /// <returns>How many waits it erased.</returns>
    public Task<int> EraseSelfServiceAsync(CancellationToken cancellationToken)
    {
        var endedBy = DailyCeilingStore.Now(clock) - RecoveryWait.Reset;
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.recovery_waits
            where id in (
              select id from identity.recovery_waits
              where stops = 0 or last_ended_at <= {endedBy}
              order by normalized_value collate "C"
              limit {BatchSize}
              for update skip locked)
            """,
            cancellationToken);
    }

    /// <summary>
    /// Erases one batch of the assisted waits that were only held, or that have passed (ADR-ARCH-056 decision 1), in the
    /// same order.
    /// </summary>
    /// <returns>How many waits it erased.</returns>
    public Task<int> EraseAssistedAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.assisted_recovery_waits
            where id in (
              select id from identity.assisted_recovery_waits
              where waits_until is null or waits_until <= {now}
              order by normalized_value collate "C"
              limit {BatchSize}
              for update skip locked)
            """,
            cancellationToken);
    }
}
