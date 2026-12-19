using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that erases the code challenges no longer needed (ADR-ARCH-079 decision 1), through
/// <see cref="CodeChallengeErasure"/>, each batch in a unit of work of its own, again while a full batch comes back.
/// </summary>
internal sealed class CodeChallengeErasureJob(CodeChallengeErasure erasure) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await erasure.EraseAsync(cancellationToken).ConfigureAwait(false) == CodeChallengeErasure.BatchSize;
}
