namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// A piece of work the identity host's scheduler runs at every run that calls a service outside the
/// database, registered with <see cref="SchedulerRegistration.AddScheduledCall{TJob, TClaim}"/>: no call
/// is made inside a transaction, so that no row stays locked, and no connection stays in a transaction,
/// while a provider answers (ADR-ARCH-062; F2 of #269's diff review).
/// </summary>
/// <remarks>
/// <para>
/// A run takes it in three steps, each in a scope of its own that resolves the job again:
/// <see cref="ClaimAsync"/> in a unit of work, MicroKit's <c>ITransactionalUnitOfWork</c> without a
/// subject, which commits before any call; <see cref="CallAsync"/> for each claim in turn, with no unit
/// of work and no transaction; then <see cref="RecordAsync"/> in a new unit of work. The job never opens a
/// unit of work or a transaction itself.
/// </para>
/// <para>
/// A claim whose record is never made, the record failing or the host stopping, stays as the claim left
/// it: the job decides, in its claim, when it is taken again. A call that throws ends the run's share of
/// the job before its record, as a failure the scheduler logs. Once per run: it never asks to run again.
/// </para>
/// </remarks>
/// <typeparam name="TClaim">What one claim holds: everything its call needs, fixed when claimed.</typeparam>
internal interface IScheduledCall<TClaim>
    where TClaim : class
{
    /// <summary>Decides what is to be called, and claims it, in a unit of work committed before any call.</summary>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>The claims, in the order they are to be called; none when there is nothing to call.</returns>
    Task<IReadOnlyList<TClaim>> ClaimAsync(CancellationToken cancellationToken);

    /// <summary>Makes the call of <paramref name="claim"/>, outside any unit of work and transaction.</summary>
    /// <param name="claim">One of the claims <see cref="ClaimAsync"/> made.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>True when the call succeeded.</returns>
    Task<bool> CallAsync(TClaim claim, CancellationToken cancellationToken);

    /// <summary>Records what every call did, in a new unit of work.</summary>
    /// <param name="outcomes">Each claim with whether its call succeeded, in the order called.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    Task RecordAsync(IReadOnlyList<CallOutcome<TClaim>> outcomes, CancellationToken cancellationToken);
}

/// <summary>A claim of an <see cref="IScheduledCall{TClaim}"/> and whether its call succeeded.</summary>
/// <typeparam name="TClaim">What one claim holds.</typeparam>
/// <param name="Claim">The claim.</param>
/// <param name="Succeeded">Whether its call succeeded.</param>
internal sealed record CallOutcome<TClaim>(TClaim Claim, bool Succeeded)
    where TClaim : class;
