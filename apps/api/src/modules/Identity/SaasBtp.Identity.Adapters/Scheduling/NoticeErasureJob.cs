using SaasBtp.Identity.Adapters.Persistence.Notices;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that erases the notices past their kept time, with their sends, stop secrets and delivery
/// statuses (ADR-ARCH-079 decision 2), through <see cref="NoticeErasure"/>, each batch in a unit of work of its own,
/// again while a full batch comes back.
/// </summary>
internal sealed class NoticeErasureJob(NoticeErasure erasure) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await erasure.EraseAsync(cancellationToken).ConfigureAwait(false) == NoticeErasure.BatchSize;
}
