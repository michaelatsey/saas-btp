namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// A piece of work the identity host's scheduler runs at every run that calls a service outside the
/// database, registered with <see cref="SchedulerRegistration.AddScheduledCall{TJob, TClaim, TResult}"/>: no
/// call is made inside a transaction, so that no row stays locked, and no connection stays in a
/// transaction, while a provider answers (ADR-ARCH-062; F2 of #269's diff review).
/// </summary>
/// <remarks>
/// <para>
/// A run takes it in three steps, each in a scope of its own that resolves the job again:
/// <see cref="ClaimAsync"/> in a unit of work, MicroKit's <c>ITransactionalUnitOfWork</c> without a
/// subject, which commits before any call; <see cref="CallAsync"/> for each claim in turn, with no unit
/// of work and no transaction; then <see cref="RecordAsync"/> in a new unit of work, given what each call
/// returned. The job never opens a unit of work or a transaction itself. A job that also implements
/// <see cref="IScheduledCallCheck{TClaim}"/> has each claim checked again, in a unit of work of its own
/// committed before its call.
/// </para>
/// <para>
/// A call's result is what its record needs of the service's answer, such as the provider's identifier of
/// a message it accepted (#275): <c>null</c> when the call failed. A claim whose record is never made, the
/// record failing or the host stopping, stays as the claim left it: the job decides, in its claim, when it
/// is taken again. A call that throws ends the run's share of the job before its record, as a failure the
/// scheduler logs; a job whose calls must not hold back each other's records catches its own failures
/// and returns <c>null</c>. Once per run: it never asks to run again.
/// </para>
/// </remarks>
/// <typeparam name="TClaim">What one claim holds: everything its call needs, fixed when claimed.</typeparam>
/// <typeparam name="TResult">What a call that succeeded returns for its record.</typeparam>
internal interface IScheduledCall<TClaim, TResult>
    where TClaim : class
    where TResult : class
{
    /// <summary>Decides what is to be called, and claims it, in a unit of work committed before any call.</summary>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>The claims, in the order they are to be called; none when there is nothing to call.</returns>
    Task<IReadOnlyList<TClaim>> ClaimAsync(CancellationToken cancellationToken);

    /// <summary>Makes the call of <paramref name="claim"/>, outside any unit of work and transaction.</summary>
    /// <param name="claim">One of the claims <see cref="ClaimAsync"/> made.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>What the call returned for its record when it succeeded; <c>null</c> when it failed.</returns>
    Task<TResult?> CallAsync(TClaim claim, CancellationToken cancellationToken);

    /// <summary>Records what every call did, in a new unit of work.</summary>
    /// <param name="outcomes">Each claim with its call's result, in the order called.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    Task RecordAsync(IReadOnlyList<CallOutcome<TClaim, TResult>> outcomes, CancellationToken cancellationToken);
}

/// <summary>
/// The check an <see cref="IScheduledCall{TClaim, TResult}"/> may add before each of its calls: the runner
/// asks it, in a unit of work of its own committed before the call, whether the claim is still to be
/// called, since a claim made at the start of a run may have become moot while the calls before it were
/// answered (#275's plan review). A claim no longer to be called is not called, and is recorded as a
/// failed call.
/// </summary>
/// <typeparam name="TClaim">What one claim holds.</typeparam>
internal interface IScheduledCallCheck<in TClaim>
    where TClaim : class
{
    /// <summary>Whether <paramref name="claim"/> is still to be called, read in the unit of work the runner opens.</summary>
    /// <param name="claim">One of the claims the job made.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>True when its call is to be made now.</returns>
    Task<bool> StillDueAsync(TClaim claim, CancellationToken cancellationToken);
}

/// <summary>A claim of an <see cref="IScheduledCall{TClaim, TResult}"/> and what its call returned.</summary>
/// <typeparam name="TClaim">What one claim holds.</typeparam>
/// <typeparam name="TResult">What a call that succeeded returns.</typeparam>
/// <param name="Claim">The claim.</param>
/// <param name="Result">What its call returned; <c>null</c> when it failed or was not made.</param>
internal sealed record CallOutcome<TClaim, TResult>(TClaim Claim, TResult? Result)
    where TClaim : class
    where TResult : class
{
    /// <summary>Whether the call succeeded.</summary>
    public bool Succeeded => Result is not null;
}
