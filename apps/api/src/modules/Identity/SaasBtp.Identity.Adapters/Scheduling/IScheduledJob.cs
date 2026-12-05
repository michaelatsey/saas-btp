namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// A piece of work the identity host's scheduler runs at every run (contract.md §5), registered with
/// <see cref="SchedulerRegistration.AddScheduledJob{TJob}"/>.
/// </summary>
/// <remarks>
/// The scheduler resolves the job in a scope of its own and calls <see cref="RunAsync"/> inside that
/// scope's unit of work, MicroKit's <c>ITransactionalUnitOfWork</c>, which has no subject in this module
/// (ADR-ARCH-053 decision 4): the job takes its stores through its constructor, and never opens a
/// unit of work or a transaction itself.
/// </remarks>
internal interface IScheduledJob
{
    /// <summary>Runs one unit of work's share of the job.</summary>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>
    /// True when the scheduler is to run the job again within the same run, in a new scope and a new unit
    /// of work, after this one commits; false when the job is done for this run.
    /// </returns>
    Task<bool> RunAsync(CancellationToken cancellationToken);
}
