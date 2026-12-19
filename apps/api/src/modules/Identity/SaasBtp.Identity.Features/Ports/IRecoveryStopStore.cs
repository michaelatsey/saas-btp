namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The unit of work of a recovery's stop by someone who is not signed in (contract.md §3.1, §3.3, §5; #283, #284): the
/// stop has no session to read again, which <see cref="ISessionStore"/>'s unit of work is for.
/// </summary>
internal interface IRecoveryStopStore
{
    /// <summary>
    /// Runs <paramref name="operation"/> in one unit of work, flushes what it changed and commits, whatever its outcome: a
    /// refusal keeps the failure it counted against the contact or the notice. An exception rolls everything back.
    /// </summary>
    /// <typeparam name="TOutcome">What the operation comes to; nullable when it may come to nothing.</typeparam>
    /// <param name="operation">The operation.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>What the operation returned, committed.</returns>
    Task<TOutcome> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome>> operation, CancellationToken cancellationToken = default)
        where TOutcome : class?;
}
