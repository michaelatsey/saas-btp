using SaasBtp.Identity.Adapters.Persistence.DailyCounts;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that deletes the daily ceiling counts of past days (UTC) once no alert of theirs
/// is due (ADR-ARCH-055 decision 5, ADR-ARCH-062), through <see cref="DailyCountAlerts.PruneAsync"/>, each
/// batch in a unit of work of its own, again while a full batch comes back: a count with a threshold
/// reached and not yet sent is kept until <see cref="DailyCeilingAlerts"/> has sent it, and today's counts
/// are never deleted.
/// </summary>
internal sealed class DailyCountPruning(DailyCountAlerts counts) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await counts.PruneAsync(cancellationToken).ConfigureAwait(false) == DailyCountAlerts.PruneBatchSize;
}
