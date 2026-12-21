using SaasBtp.Identity.Adapters.Persistence.Records;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that deletes the records past their 2 years (ADR-ARCH-050 decision 4, ADR-ARCH-081), through
/// <see cref="RecordRetention"/>, each batch in a unit of work of its own, again while a kind deletes a full batch.
/// Registered before <see cref="NoticeErasureJob"/>, so that a notice a deleted dispute held is erased in the same run.
/// </summary>
internal sealed class RecordRetentionJob(RecordRetention retention) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        (await retention.DeleteAsync(cancellationToken).ConfigureAwait(false)).Full;
}
