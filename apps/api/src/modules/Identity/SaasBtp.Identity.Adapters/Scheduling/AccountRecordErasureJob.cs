using SaasBtp.Identity.Adapters.Persistence.Accounts;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that erases the factor proofs that serve nothing, the factor failures that count towards no
/// lock and the ended recoveries past their kept time (ADR-ARCH-079 decisions 4 and 5), through
/// <see cref="AccountRecordErasure"/>, each batch of accounts in a unit of work of its own, again while a full batch
/// comes back.
/// </summary>
internal sealed class AccountRecordErasureJob(AccountRecordErasure erasure) : IScheduledJob
{
    /// <inheritdoc />
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await erasure.EraseAsync(cancellationToken).ConfigureAwait(false) == AccountRecordErasure.BatchSize;
}
